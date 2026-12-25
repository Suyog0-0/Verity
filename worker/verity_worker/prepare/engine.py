"""The preparation workflow, as a LangGraph graph. Each node does one stage and records its result.

    first          verify → profile → propose                                 ends waiting for answers, or for approval
    answered       verify → propose                                           ends waiting for approval
    approved       verify → write_code → execute → validate → store           ends ready for review
                                                         ↳ repair             ends waiting for approval of the repaired plan

A person stands between these rounds. The worker lets go of the run each time, and nothing is cleaned without their approval of
the exact plan. The graph decides the order. The database decides whether a move is allowed and whether this worker still owns
the run, so a stopped, slow or duplicate worker can't write a result.
"""
from __future__ import annotations

import hashlib
import json
import logging
import shutil
import tempfile
import time
from dataclasses import dataclass
from datetime import datetime, timezone
from pathlib import Path
from typing import Protocol, TypedDict

from langgraph.graph import END, START, StateGraph

from ..service import Stopping, go_on
from . import plan as plans, questions
from .sandbox import JOBS, Sandbox

log = logging.getLogger("verity.prepare")
MAX_FILE_BYTES = 50 * 2**20
HEARTBEAT_S = 60
# There is no AI client in this program: nothing found in a file may leave for a model.
AI_OFF = "No AI was used. The plan holds only fixed rules, approved lists and your own answers, and any other unclear value was set aside for you."


class LostClaim(Exception):
    """Another worker has this run now, or the batch was revised. Stop at once and write nothing."""


class Stop(Exception):
    """The run ends here, for a reason a person can act on. blocked = the input can't be used; failed = we tried."""

    def __init__(self, status: str, code: str, message: str, result: dict | None = None):
        super().__init__(code)
        self.status, self.code, self.message, self.result = status, code, message, result


@dataclass(frozen=True)
class Run:
    run_id: str
    owner_id: str
    batch_id: str
    revision: int
    attempt: int
    as_of: str  # the day the batch was finished: "today" for every date check, so a rerun gives the same answer
    expected: list[str]
    files: list[dict]
    plan: dict | None = None
    plan_hash: str | None = None
    # What earlier rounds and a person left behind. None = it hasn't happened yet.
    profile: dict | None = None
    questions: list[dict] | None = None  # each with the newest decision
    approval: dict | None = None


class Records(Protocol):
    def advance(self, result: dict, following: str) -> None: ...
    def heartbeat(self) -> None: ...
    def ask(self, questions: list[dict]) -> None: ...
    def propose(self, plan: dict, facts: dict) -> None: ...
    def finish(self, status: str, code: str | None, message: str | None, result: dict | None, report: dict | None = None, artifacts: list | None = None) -> str: ...


class Files(Protocol):
    def read(self, path: str): ...  # yields blocks of bytes
    def write(self, name: str, source: Path) -> str: ...  # returns the stored path


class State(TypedDict, total=False):
    profile: dict
    code: str
    result: dict
    runs: list
    status: str


class Preparation:
    def __init__(self, run: Run, records: Records, files: Files, sandbox: Sandbox, work: Path):
        self.run, self.records, self.files, self.sandbox = run, records, files, sandbox
        self.last_beat = time.monotonic()
        self.inputs, self.code, self.out, self.rules, self.result = (work / n for n in ("in", "code", "out", "rules", "result"))
        for folder in (self.inputs, self.code, self.rules):
            folder.mkdir()
        self.datasets = [d for d in plans.CHECKS["datasets"] if d in run.expected]  # in dependency order
        shutil.copy(JOBS / "cleaning.py", self.code)
        self.context = {"checks": plans.CHECKS, "datasets": self.datasets, "as_of": run.as_of, "run_id": run.run_id,
                        "now": datetime.now(timezone.utc).isoformat(timespec="seconds")}
        (self.rules / "context.json").write_text(json.dumps(self.context))

    # ---------- Stages ----------
    def verify(self, _: State) -> State:
        names = [f["dataset"] for f in self.run.files]
        if sorted(names) != sorted(self.run.expected):
            raise Stop("blocked", "missing_dataset", "The finished batch doesn't list exactly one file for every expected dataset.")
        for d in self.datasets:
            parent = plans.CHECKS["datasets"][d].get("parent")
            if parent and parent["dataset"] not in names:
                raise Stop("blocked", "missing_dependency", f"The {d} file needs a {parent['dataset']} file in the same batch.")
        checked = []
        for f in self.run.files:
            if not f["accepted"]:
                raise Stop("blocked", "file_not_accepted", f"The {f['dataset']} file is no longer the accepted one.")
            digest, size, target = hashlib.sha256(), 0, self.inputs / f"{f['dataset']}.csv"
            with target.open("wb") as copy:
                for block in self.files.read(f["path"]):
                    size += len(block)
                    if size > MAX_FILE_BYTES:
                        break
                    digest.update(block)
                    copy.write(block)
            target.chmod(0o444)
            if size != f["sizeBytes"] or digest.hexdigest() != f["sha256"]:
                raise Stop("blocked", "sha256_mismatch", f"The stored {f['dataset']} file changed after it was accepted, so nothing was run.",
                           {"dataset": f["dataset"], "uploadId": f["uploadId"]})
            checked.append({k: f[k] for k in ("dataset", "uploadId", "sha256", "sizeBytes")})
        if self.run.profile:  # these exact bytes were measured in an earlier round
            return {"runs": [], "profile": self.run.profile}
        self.records.advance({"files": checked}, "profiling")
        return {"runs": []}

    def profile(self, _: State) -> State:
        outcome = self.job("profile_job.py", {self.inputs: "/in", self.rules: "/rules"}, self.out)
        if outcome.result != "ok":
            raise Stop("failed", f"profiling_{outcome.result}", "The files couldn't be measured inside the time and memory limits.")
        profile = json.loads((self.out / "profile.json").read_text())
        self.records.advance(profile, "generating_rules")
        return {"profile": profile}

    def propose(self, state: State) -> State:
        profile, asked = state["profile"], self.run.questions
        settled, mappings = plans.approved(self.run.batch_id, self.run.revision, self.run.files, profile)
        if asked is None and (open_ones := questions.ask(profile, settled)):
            self.records.ask(open_ones)
            return {"status": "awaiting_answers"}
        about = {**self.about(), "columns": {d: [*data["columns"]] for d, data in profile["datasets"].items()},
                 "answers": {q["key"]: q["decision"] for q in asked or []}}
        version = self.run.plan["version"] + 1 if self.run.plan else 1
        frozen = plans.build(profile, [], [], [*settled, *questions.rules(asked or [], profile)], mappings, version, about)
        log.info("run %s: %s", self.run.run_id, AI_OFF)
        return self.hand_over({**frozen, "model": None, "sentToModel": {}, "modelSkipped": AI_OFF}, profile)

    def write_code(self, state: State) -> State:
        """Only an approved plan gets this far. The database checks the same things again before it lets the stage begin."""
        plan, given = self.run.plan, self.run.approval
        if not given or given["planHash"] != self.run.plan_hash or given["planVersion"] != plan["version"] or given["inputs"] != self.about()["inputs"]:
            raise Stop("failed", "not_approved", "This plan has no approval for these exact files, so nothing was run.")
        if plans.digest(plan) != self.run.plan_hash or plan["checks_sha256"] != plans.digest(plans.CHECKS) or any(plan.get(k) != v for k, v in self.about().items()):
            raise Stop("failed", "plan_changed", "The approved plan no longer matches its fingerprint, so nothing was run.")
        code = plans.render(plan)
        plans.inspect(code)
        (self.code / "clean.py").write_text(code)
        (self.rules / "plan.json").write_text(json.dumps(plan))
        self.records.advance({"code": code, "codeSha256": hashlib.sha256(code.encode()).hexdigest(), "planSha256": self.run.plan_hash}, "executing")
        return {"code": code}

    def execute(self, state: State) -> State:
        # No /rules here: the cleaning code never sees the checks it will be judged by.
        outcome = self.job("clean.py", {self.inputs: "/in"}, self.out)
        ran = {"planVersion": self.run.plan["version"], "outcome": outcome.result, "seconds": outcome.seconds, "image": self.sandbox.image}
        if outcome.result != "ok":
            raise Stop("failed", f"cleaning_{outcome.result}", "The cleaning code didn't finish inside the sandbox's limits. Nothing was kept.", ran)
        # What a person will approve in phase 4, before any check of the result. Until then it is only recorded.
        ran["outputSha256"] = plans.digest({str(p.parent.relative_to(self.out)): hashlib.sha256(p.read_bytes()).hexdigest() for p in self.out.glob("*/*/part-*.csv")})
        self.records.advance(ran, "validating_outputs")
        return {"runs": [*state["runs"], ran]}

    def validate(self, state: State) -> State:
        outcome = self.job("validate_job.py", {self.inputs: "/in", self.out: "/out", self.rules: "/rules"}, self.result)
        if outcome.result != "ok":
            raise Stop("failed", f"validation_{outcome.result}", "The result couldn't be checked, so it wasn't kept.")
        result = json.loads((self.result / "result.json").read_text())
        failed = [c for c in result["checks"] if not c["passed"]]
        summary = {"passed": result["passed"] and not failed, "checks": result["checks"], "totals": result["totals"]}
        if summary["passed"]:
            self.records.advance(summary, "storing")
        elif plans.repair(self.run.plan, failed):
            self.records.advance(summary, "repairing")
        else:
            names = ", ".join(c["check"] for c in failed[:5])
            raise Stop("failed", "validation_failed", f"The cleaned files failed checks that can't be repaired safely: {names}.", summary)
        return {"result": result}

    def repair(self, state: State) -> State:
        """A repaired plan is a changed plan: it goes back to a person, and this result is dropped."""
        failed = [c for c in state["result"]["checks"] if not c["passed"]]
        return self.hand_over({**plans.repair(self.run.plan, failed), "because": [c["check"] for c in failed]}, state["profile"])

    def store(self, state: State) -> State:
        result, artifacts = state["result"], []
        for name, info in result["files"].items():
            path = self.files.write(name, self.result / name)
            stored = hashlib.sha256()
            for block in self.files.read(path):
                stored.update(block)
            if stored.hexdigest() != info["sha256"]:
                raise Stop("failed", "store_mismatch", "A stored result didn't match what was validated.")
            artifacts.append({"name": name, "path": path, **info})
        self.records.finish("ready_for_review", None, None, {"files": result["files"]}, self.report(state), artifacts)
        return {"status": "ready_for_review"}

    # ---------- Helpers ----------
    def about(self) -> dict:
        """What ties a plan to one batch and its exact files."""
        return {"batch": self.run.batch_id, "revision": self.run.revision, "inputs": [{k: f[k] for k in ("dataset", "uploadId", "sha256")} for f in self.run.files]}

    def hand_over(self, frozen: dict, profile: dict) -> State:
        self.records.propose(frozen, {"rows": {d: data["rows"] for d, data in profile["datasets"].items()}, "warnings": profile["suspicious"]})
        return {"status": "awaiting_approval"}

    def job(self, script: str, read_only: dict[Path, str], writable: Path):
        shutil.rmtree(writable, ignore_errors=True)
        writable.mkdir()
        writable.chmod(0o777)  # the sandbox user must be able to write; the folder above is private to this user
        code = self.code / script
        if (JOBS / script).exists():
            shutil.copy(JOBS / script, code)
        return self.sandbox.run(f"/code/{script}", {**read_only, self.code: "/code"}, {writable: "/result" if writable == self.result else "/out"}, self.beat)

    def beat(self) -> None:
        go_on()
        if time.monotonic() - self.last_beat >= HEARTBEAT_S:
            self.records.heartbeat()
            self.last_beat = time.monotonic()

    def report(self, state: State) -> dict:
        result, plan = state["result"], self.run.plan
        totals = {k: sum(t[k] for t in result["totals"].values()) for k in ("received", "clean", "set_aside", "duplicates")}
        rules = [{**r, "changed": result["changes"].get(r["id"], 0)} for r in plan["rules"] if r["op"] in ("map_values", "parse_dates")]
        return {
            "totals": totals, "datasets": result["totals"], "changes": rules, "refused": [],
            "suspicious": state["profile"]["suspicious"], "repairs": plan.get("repairs", 0),
            "checks": {"passed": len(result["checks"]), "failed": 0}, "model": None, **({} if any(r["origin"] == "model" for r in plan["rules"]) else {"modelSkipped": AI_OFF}),
            "provenance": {
                "inputs": {f["dataset"]: f["sha256"] for f in self.run.files}, "outputs": {n: f["sha256"] for n, f in result["files"].items()},
                "profileVersion": state["profile"]["version"], "checksVersion": plans.CHECKS["version"], "checksSha256": plan["checks_sha256"], "approvedMappings": plan.get("approved_mappings"),
                "planVersion": plan["version"], "planSha256": self.run.plan_hash, "planApproval": self.run.approval.get("id"), "codeSha256": hashlib.sha256(state["code"].encode()).hexdigest(),
                "sandboxImage": self.sandbox.image, "attempt": self.run.attempt, "executions": state["runs"]}}

    def graph(self):
        g = StateGraph(State)
        for node in ("verify", "profile", "propose", "write_code", "execute", "validate", "repair", "store"):
            g.add_node(node, getattr(self, node))
        g.add_edge(START, "verify")
        g.add_conditional_edges("verify", lambda _: "write_code" if self.run.approval else "propose" if self.run.profile else "profile", ["write_code", "propose", "profile"])
        g.add_edge("profile", "propose")
        g.add_edge("propose", END)
        g.add_edge("write_code", "execute")
        g.add_edge("execute", "validate")
        g.add_conditional_edges("validate", lambda s: "store" if all(c["passed"] for c in s["result"]["checks"]) else "repair", ["store", "repair"])
        g.add_edge("repair", END)
        g.add_edge("store", END)
        return g.compile()


def prepare(run: Run, records: Records, files: Files, sandbox: Sandbox) -> str:
    """Do one round of a run. It always ends in a recorded result or in waiting for a person, unless the claim was lost."""
    with tempfile.TemporaryDirectory(prefix="verity-") as work:  # private to this user, and removed whatever happens
        try:
            return Preparation(run, records, files, sandbox, Path(work)).graph().invoke({})["status"]
        except LostClaim as exc:
            log.warning("run %s stopped: %s", run.run_id, exc)
            return str(exc)
        except Stop as stop:
            return records.finish(stop.status, stop.code, stop.message, stop.result)
        except Stopping:
            return records.finish("queued", "worker_stopping", "The preparation worker was restarted, so this run starts again.", None)
        except Exception as exc:  # our bug, or Docker, Storage or the network. The text may hold data, so only its type is kept.
            log.error("run %s hit %s", run.run_id, type(exc).__name__)
            return records.finish("queued", "worker_error", f"The preparation worker had a problem ({type(exc).__name__}).", None)
