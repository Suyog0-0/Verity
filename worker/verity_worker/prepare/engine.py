"""The preparation workflow, as a LangGraph graph. Each node does one stage and records its result.

    first          verify → profile → propose                                 ends waiting for answers, or for approval. A file with other columns ends
                                                                              after profile first, waiting for which column is which
    answered       verify → propose                                           ends waiting for approval
    plan approved  verify → write_code → execute → review                     ends waiting for approval of the cleaned files
    both approved  verify → reopen → validate → store                         ends ready for review
                                              ↳ repair                        ends waiting for approval of the repaired plan

A person stands between these rounds. The worker lets go of the run each time. Nothing is cleaned without their approval of the
exact plan, and Great Expectations never sees a result without their approval of those exact files. After that second approval
the stored files are fetched and compared again, and nothing is cleaned a second time. The graph decides the order. The database decides whether a move is allowed and whether this worker still owns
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
from . import columns, plan as plans, questions
from .sandbox import JOBS, Sandbox

log = logging.getLogger("verity.prepare")
MAX_FILE_BYTES = 50 * 2**20
HEARTBEAT_S = 60
# There is no AI client in this program: nothing found in a file may leave for a model.
AI_OFF = "No AI was used. The plan holds only fixed rules, approved lists and your own answers, and any other unclear value was set aside for you."


SUGGESTED = "Suggestions were made for some questions, and the plan shows them. They decided nothing: every rule is a fixed one, from an approved list, or from your own answer."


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
    approval: dict | None = None  # of the plan. Its "output" is there only when the cleaned files were approved too


class Records(Protocol):
    def advance(self, result: dict, following: str) -> None: ...
    def heartbeat(self) -> None: ...
    def ask(self, questions: list[dict]) -> None: ...
    def suggestions(self) -> list[dict]: ...
    def propose(self, plan: dict, facts: dict) -> None: ...
    def review(self, manifest: dict, digest: str, artifacts: list) -> None: ...
    def finish(self, status: str, code: str | None, message: str | None, result: dict | None, report: dict | None = None, artifacts: list | None = None) -> str: ...


class Files(Protocol):
    def read(self, path: str): ...  # yields blocks of bytes
    def write(self, name: str, source: Path) -> str: ...  # returns the stored path


class State(TypedDict, total=False):
    profile: dict
    code: str
    ran: dict
    result: dict
    status: str


class Preparation:
    def __init__(self, run: Run, records: Records, files: Files, sandbox: Sandbox, work: Path):
        self.run, self.records, self.files, self.sandbox = run, records, files, sandbox
        self.last_beat = time.monotonic()
        self.inputs, self.code, self.out, self.rules, self.result = (work / n for n in ("in", "code", "out", "rules", "result"))
        self.tables = self.inputs  # what is measured and cleaned: the uploads themselves, unless one has to be read into a table first
        for folder in (self.inputs, self.code, self.rules):
            folder.mkdir()
        self.datasets = [d for d in plans.CHECKS["datasets"] if d in run.expected]  # in dependency order
        for library in ("cleaning.py", "uneven.py"):
            shutil.copy(JOBS / library, self.code)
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
            if f["sizeBytes"] > MAX_FILE_BYTES or not self.fetch(f["path"], self.inputs / f"{f['dataset']}.csv", f["sizeBytes"], f["sha256"]):
                raise Stop("blocked", "sha256_mismatch", f"The stored {f['dataset']} file changed after it was accepted, so nothing was run.",
                           {"dataset": f["dataset"], "uploadId": f["uploadId"]})
            checked.append({k: f[k] for k in ("dataset", "uploadId", "sha256", "sizeBytes")})
        if self.run.profile:  # these exact bytes were measured in an earlier round
            return {"profile": self.run.profile}
        self.records.advance({"files": checked}, "profiling")
        return {}

    def read(self, formats: dict) -> dict:
        """Make plain tables of the files that aren't a CSV with Verity's own columns. The others stay as they are, beside them."""
        (self.rules / "formats.json").write_text(json.dumps(formats))
        outcome = self.job("read_job.py", {self.inputs: "/in", self.rules: "/rules"}, self.out)
        if outcome.result != "ok":
            raise Stop("failed", f"reading_{outcome.result}", "A file couldn't be read the way it was read when you uploaded it, so nothing was kept.")
        found = json.loads((self.out / "tables.json").read_text())
        if any((found[d]["records"], len(found[d]["columns"])) != (how["records"], len(how["columns"]) if isinstance(how["columns"], list) else how["columns"]) for d, how in formats.items()):
            raise Stop("failed", "reading_differs", "A file has other records or fields than when you uploaded it, so nothing was kept.")
        self.tables = self.inputs.with_name("tables")
        shutil.rmtree(self.tables, ignore_errors=True)
        self.tables.mkdir()
        for d in self.datasets:
            shutil.copy((self.out if d in formats else self.inputs) / f"{d}.csv", self.tables / f"{d}.csv")
        return found

    def tried(self, layouts: dict) -> dict:
        """What each way of reading a file gives, so a person can compare them. A way that doesn't work has nothing to show."""
        out = {}
        for i in range(max(map(len, layouts.values()))):
            try:
                out |= {(d, i): t["shown"] for d, t in self.read({d: ways[i] for d, ways in layouts.items() if i < len(ways)}).items()}
            except Stop as e:
                log.info("run %s: reading %d can't be shown (%s)", self.run.run_id, i + 1, e.code)
        return out

    def profile(self, _: State) -> State:
        shape = {}
        if layouts := {f["dataset"]: f["layout"]["formats"] for f in self.run.files if f.get("layout")}:
            said = self.run.questions or []
            picked = {q["key"]: int(q["decision"]["choice"]) for q in said if q["body"]["subject"] == "format" and q["decision"]}
            if (unclear := columns.ask_formats(layouts)) and any(q["key"] not in picked for q in unclear):
                self.records.ask(columns.ask_formats(layouts, self.tried({d: ways for d, ways in layouts.items() if len(ways) > 1})))
                return {"status": "awaiting_answers"}
            formats = {d: ways[picked.get(f"{d}:format", 0)] for d, ways in layouts.items()}
            tables = self.read(formats)
            if any(q["key"] not in {x["key"] for x in said if x["decision"]} for q in columns.ask(tables)):
                self.records.ask(columns.ask(tables))
                return {"status": "awaiting_answers"}
            chosen = columns.rules(tables, said)
            shape = {"formats": {d: {**how, "columns": [c["name"] for c in tables[d]["columns"]], "unused": columns.unused(tables[d], d, chosen)} for d, how in formats.items()},
                     "rules": [r.model_dump(exclude_none=True) for r in chosen], "shown": {d: t["shown"] for d, t in tables.items()}}
            self.context["shape"] = {d: [(r.op, *plans.arguments(r)) for r in chosen if r.dataset == d and r.op in plans.COLUMN_OPS] for d in formats}
            (self.rules / "context.json").write_text(json.dumps(self.context))
        outcome = self.job("profile_job.py", {self.tables: "/in", self.rules: "/rules"}, self.out)
        if outcome.result != "ok":
            raise Stop("failed", f"profiling_{outcome.result}", "The files couldn't be measured inside the time and memory limits.")
        profile = {**json.loads((self.out / "profile.json").read_text()), **({"shape": shape} if shape else {})}
        if shape:
            profile["suspicious"] += columns.notes(tables, chosen)
        self.records.advance(profile, "generating_rules")
        return {"profile": profile}

    def propose(self, state: State) -> State:
        profile, asked = state["profile"], self.run.questions
        settled, mappings = plans.approved(self.run.batch_id, self.run.revision, self.run.files, profile)
        shape = profile.get("shape", {"formats": {}, "rules": []})
        settled = [*settled, *(plans.Rule(**r) for r in shape["rules"])]
        if asked != [] and not any(q["body"]["subject"] not in ("format", "column") for q in asked or []) and (open_ones := questions.ask(profile, settled)):
            self.records.ask(open_ones)
            return {"status": "awaiting_answers"}
        about = {**self.about(), "columns": {d: [*data["columns"]] for d, data in profile["datasets"].items()},
                 **({"formats": shape["formats"]} if shape["formats"] else {}), "answers": {q["key"]: q["decision"] for q in asked or []}}
        version = self.run.plan["version"] + 1 if self.run.plan else 1
        settled = [*settled, *questions.rules(asked or [], profile)]
        if suggested := self.suggested(asked, settled):
            about["suggested"] = suggested
        frozen = plans.build(profile, [], [], settled, mappings, version, about)
        why = SUGGESTED if suggested else AI_OFF
        log.info("run %s: %s", self.run.run_id, why)
        return self.hand_over({**frozen, "model": None, "sentToModel": {}, "modelSkipped": why}, profile)

    def suggested(self, asked: list[dict] | None, settled: list) -> list[dict]:
        if not asked or not (made := self.records.suggestions()):
            return []
        try:
            return questions.suggested(made, asked, settled)
        except (ValueError, KeyError, TypeError):  # never its text: it can quote the file. The plan doesn't need it, because the rules come from the answers
            log.warning("run %s: the saved suggestions don't fit the questions, so the plan leaves them out", self.run.run_id)
            return []

    def write_code(self, state: State) -> State:
        plan = self.approved_plan()
        code = plans.render(plan)
        plans.inspect(code)
        if plan.get("formats"):
            self.read(plan["formats"])
        (self.code / "clean.py").write_text(code)
        (self.rules / "plan.json").write_text(json.dumps(plan))
        self.records.advance({"code": code, "codeSha256": hashlib.sha256(code.encode()).hexdigest(), "planSha256": self.run.plan_hash}, "executing")
        return {"code": code}

    def approved_plan(self) -> dict:
        """Only an approved plan gets past this. The database checks the same things again before it lets a stage begin."""
        plan, given = self.run.plan, self.run.approval
        if not given or given["planHash"] != self.run.plan_hash or given["planVersion"] != plan["version"] or given["inputs"] != self.about()["inputs"]:
            raise Stop("failed", "not_approved", "This plan has no approval for these exact files, so nothing was run.")
        if plans.digest(plan) != self.run.plan_hash or plan["checks_sha256"] != plans.digest(plans.CHECKS) or plan.get("steps") != plans.versions(plan["rules"]) or any(plan.get(k) != v for k, v in self.about().items()):
            raise Stop("failed", "plan_changed", "The approved plan no longer matches its fingerprint, so nothing was run.")
        try:
            plans.check(plan)
        except ValueError:
            raise Stop("failed", "plan_not_allowed", "The approved plan holds something that isn't a known cleaning step for these files, so nothing was run.") from None
        return plan

    def execute(self, state: State) -> State:
        # No /rules here: the cleaning code never sees the checks it will be judged by.
        outcome = self.job("clean.py", {self.tables: "/in"}, self.out)
        ran = {"planVersion": self.run.plan["version"], "outcome": outcome.result, "seconds": outcome.seconds, "image": self.sandbox.image}
        if outcome.result != "ok":
            raise Stop("failed", f"cleaning_{outcome.result}", "The cleaning code didn't finish inside the sandbox's limits. Nothing was kept.", ran)
        return {"ran": ran}

    def review(self, state: State) -> State:
        """Audit the result, store it once, and hand over its exact description. What a person approves is that description's fingerprint."""
        audit = self.judge("audit_job.py", {**({self.inputs: "/original"} if self.tables != self.inputs else {}), self.tables: "/in", self.out: "/out", self.rules: "/rules"})
        if failed := [c["check"] for c in audit["checks"] if not c["passed"]]:  # broken code, never the data: nothing here can be repaired or approved
            raise Stop("failed", "validation_failed", f"The cleaned files failed checks that can't be repaired safely: {', '.join(failed[:5])}.", {"passed": False, **audit})
        artifacts = []
        for f in audit["files"]:
            path = self.files.write(f["name"], self.result / f["name"])
            if not self.fetch(path, self.result / f"{f['name']}.stored", f["bytes"], f["sha256"]):
                raise Stop("failed", "store_mismatch", "A stored result didn't match what was cleaned.")
            artifacts.append({**f, "path": path})
        code, library = (hashlib.sha256(text).hexdigest() for text in (state["code"].encode(), (JOBS / "cleaning.py").read_bytes()))
        manifest = {"run": self.run.run_id, **self.about(), "planVersion": self.run.plan["version"], "planSha256": self.run.plan_hash,
                    "transformationVersion": plans.digest({"code": code, "library": library, "image": self.sandbox.image}), "codeSha256": code,
                    "cleaning": state["ran"], **audit}
        self.records.review(manifest, plans.digest(manifest), artifacts)
        return {"status": "awaiting_output_review"}

    def reopen(self, _: State) -> State:
        """Fetch the approved files. A status in the database is no proof that they are still intact, so every byte is compared again."""
        self.approved_plan()
        output = self.run.approval["output"]
        manifest, artifacts = output["manifest"], output["artifacts"]
        bound = {"run": self.run.run_id, **self.about(), "planVersion": self.run.plan["version"], "planSha256": self.run.plan_hash}
        if plans.digest(manifest) != output["hash"] or any(manifest.get(k) != v for k, v in bound.items()) \
           or [{k: f[k] for k in f if k != "path"} for f in artifacts] != manifest["files"] \
           or [f["name"] for f in artifacts] != sorted(f"{d}.{kind}.csv" for d in self.datasets for kind in ("clean", "set_aside", *(["source"] if d in self.run.plan.get("formats", {}) else []))):
            raise Stop("failed", "output_changed", "The approved result no longer matches its fingerprint, so it wasn't checked.")
        self.out.mkdir()
        for f in artifacts:
            if not self.fetch(f["path"], self.out / f["name"], f["bytes"], f["sha256"]):
                raise Stop("failed", "output_changed", f"The stored file {f['name']} changed after you approved it, so it wasn't checked.")
        (self.rules / "totals.json").write_text(json.dumps(manifest["totals"]))
        self.records.advance({"outputSha256": output["hash"]}, "validating_outputs")
        return {}

    def validate(self, state: State) -> State:
        manifest = self.run.approval["output"]["manifest"]
        checks = [*manifest["checks"], *self.judge("validate_job.py", {self.out: "/approved", self.rules: "/rules"})["checks"]]
        failed = [c for c in checks if not c["passed"]]
        summary = {"passed": not failed, "checks": checks, "totals": manifest["totals"]}
        if summary["passed"]:
            self.records.advance(summary, "storing")
        elif plans.repair(self.run.plan, failed):
            self.records.advance(summary, "repairing")
        else:
            names = ", ".join(c["check"] for c in failed[:5])
            raise Stop("failed", "validation_failed", f"The cleaned files failed checks that can't be repaired safely: {names}.", summary)
        return {"result": summary}

    def repair(self, state: State) -> State:
        """A repaired plan is a changed plan: it goes back to a person, and this result is dropped."""
        failed = [c for c in state["result"]["checks"] if not c["passed"]]
        return self.hand_over({**plans.repair(self.run.plan, failed), "because": [c["check"] for c in failed]}, state["profile"])

    def store(self, state: State) -> State:
        """The files were stored before they were approved, so only the report is new."""
        output = self.run.approval["output"]
        return {"status": self.records.finish("ready_for_review", None, None, {"files": output["manifest"]["files"]}, self.report(state), output["artifacts"])}

    # ---------- Helpers ----------
    def about(self) -> dict:
        """What ties a plan to one batch and its exact files."""
        return {"batch": self.run.batch_id, "revision": self.run.revision, "inputs": [{k: f[k] for k in ("dataset", "uploadId", "sha256")} for f in self.run.files]}

    def hand_over(self, frozen: dict, profile: dict) -> State:
        shown = profile.get("shape", {}).get("shown", {})  # a profile from before this was kept has none
        self.records.propose(frozen, {"rows": {d: data["rows"] + shown.get(d, {"notes": {}})["notes"].get("unclear", 0) for d, data in profile["datasets"].items()}, "reading": shown, "warnings": profile["suspicious"],
                                      "found": {d: {c: found for c, p in data["columns"].items() if (found := {**p["problems"], **{k: p[k] for k in ("untidy", "placeholders") if k in p}})} for d, data in profile["datasets"].items()},
                                      "wanted": [{"dataset": d, "column": c, **u} for d, data in profile["datasets"].items() for c, p in data["columns"].items() for u in p.get("unread", [])]})
        return {"status": "awaiting_approval"}

    def fetch(self, path: str, target: Path, size: int, sha256: str) -> bool:
        """Download a file and say whether it is exactly the expected one."""
        digest, got = hashlib.sha256(), 0
        with target.open("wb") as copy:
            for block in self.files.read(path):
                got += len(block)
                if got > size:
                    break
                digest.update(block)
                copy.write(block)
        target.chmod(0o444)
        return got == size and digest.hexdigest() == sha256

    def judge(self, script: str, read_only: dict[Path, str]) -> dict:
        outcome = self.job(script, read_only, self.result)
        if outcome.result != "ok":
            raise Stop("failed", f"validation_{outcome.result}", "The result couldn't be checked, so it wasn't kept.")
        return json.loads((self.result / "result.json").read_text())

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
        result, plan, output = state["result"], self.run.plan, self.run.approval["output"]
        manifest = output["manifest"]
        totals = {k: sum(t[k] for t in result["totals"].values()) for k in ("received", "clean", "set_aside", "duplicates")}
        rules = [{**r, "changed": manifest["changes"].get(r["id"], 0)} for r in plan["rules"] if plans.OPERATIONS[r["op"]]["audit"] in ("exact", "explained")]
        return {
            "totals": totals, "datasets": result["totals"], "changes": rules, "refused": [],
            "suspicious": state["profile"]["suspicious"], "repairs": plan.get("repairs", 0),
            "checks": {"passed": len(result["checks"]), "failed": 0}, "model": None, **({} if any(r["origin"] == "model" for r in plan["rules"]) else {"modelSkipped": SUGGESTED if plan.get("suggested") else AI_OFF}),
            "provenance": {
                "inputs": {f["dataset"]: f["sha256"] for f in self.run.files}, "outputs": {f["name"]: f["sha256"] for f in manifest["files"]},
                "profileVersion": state["profile"]["version"], "checksVersion": plans.CHECKS["version"], "checksSha256": plan["checks_sha256"], "approvedMappings": plan.get("approved_mappings"),
                "planVersion": plan["version"], "planSha256": self.run.plan_hash, "planApproval": self.run.approval.get("id"), "outputSha256": output["hash"], "outputApproval": output.get("id"),
                "transformationVersion": manifest["transformationVersion"], "codeSha256": manifest["codeSha256"],
                "sandboxImage": manifest["cleaning"]["image"], "attempt": self.run.attempt, "executions": [manifest["cleaning"]]}}

    def graph(self):
        g = StateGraph(State)
        for node in ("verify", "profile", "propose", "write_code", "execute", "review", "reopen", "validate", "repair", "store"):
            g.add_node(node, getattr(self, node))
        g.add_edge(START, "verify")
        g.add_conditional_edges("verify", lambda _: ("reopen" if self.run.approval.get("output") else "write_code") if self.run.approval
                                else "propose" if self.run.profile else "profile", ["reopen", "write_code", "propose", "profile"])
        g.add_conditional_edges("profile", lambda s: END if s.get("status") else "propose", [END, "propose"])
        g.add_edge("propose", END)
        g.add_edge("write_code", "execute")
        g.add_edge("execute", "review")
        g.add_edge("review", END)
        g.add_edge("reopen", "validate")
        g.add_conditional_edges("validate", lambda s: "store" if s["result"]["passed"] else "repair", ["store", "repair"])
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
