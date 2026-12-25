"""The Graphify code map, with the links Graphify can't see. Local only: no AI, no network, no installs.

    python3 scripts/graph.py refresh              rebuild graphify-out/ after a large change
    python3 scripts/graph.py callers app.decide_plan
    python3 scripts/graph.py <any other graphify command>

Graphify reads C#, TypeScript, Python and the guides. This adds what joins them, read from the source text: tables and
functions in the migrations, API routes, wake-up channels and sandbox jobs. A name with no match is printed and left out,
never guessed. Needs Python 3.9 or later, and graphify already installed. Guide: docs/code-map.md
"""

from __future__ import annotations  # the Python that comes with macOS is 3.9

import json
import os
import re
import subprocess
import sys
from pathlib import Path

if sys.version_info < (3, 9):
    sys.exit("This needs Python 3.9 or later, and runs on " + sys.version.split()[0] + ". Run it with a newer python3.")

ROOT = Path(__file__).resolve().parent.parent
GRAPH = ROOT / "graphify-out" / "graph.json"
UV = Path.home() / ".local/share/uv"
NAME = r"\b((?:app|ask|analytics|worker_api)\.[a-z_]+)"


def graphify(*args: str) -> int:
    env = {k: v for k, v in os.environ.items() if not re.search("API_KEY|OLLAMA|TOKEN|SECRET", k)}  # so it can't call a model
    command = ["graphify"]
    try:
        subprocess.run(["graphify", "--version"], capture_output=True, check=True)
    except (OSError, subprocess.CalledProcessError):
        # shortcut: its launcher points at a Python that is gone, remove once graphify is reinstalled
        site = next(UV.glob("tools/graphifyy/lib/python3.*/site-packages"), None)
        python = site and next(UV.glob(f"python/cpython-{site.parent.name[6:]}*/bin/python3"), None)
        if not python:
            sys.exit("Can't find graphify with a Python that runs it. Looked for the graphify command, then for uv's copy in "
                     f"{UV}/tools/graphifyy with its own Python version in {UV}/python. Nothing was installed.")
        env |= {"PYTHONPATH": str(site), "PYTHONDONTWRITEBYTECODE": "1"}
        command = [str(python), "-m", "graphify"]
    return subprocess.run([*command, *args], cwd=ROOT, env=env).returncode


def files(*patterns: str):
    for pattern in patterns:
        for path in sorted(ROOT.glob(pattern)):
            name = path.relative_to(ROOT).as_posix()
            if not re.search(r"/(bin|obj|node_modules|\.venv)/|\.spec\.ts$", name):
                yield name, path.read_text(encoding="utf-8")


class Links:
    def __init__(self, graph: dict):
        self.graph, self.ids, self.missing = graph, {n["id"] for n in graph["nodes"]}, set()
        self.seen, self.code, self.files, self.labels = set(), {}, {}, {}
        for n in graph["nodes"]:
            line = int((n.get("source_location") or "L0")[1:].split("-")[0] or 0)
            if n.get("_callable"):
                self.code.setdefault(n["source_file"], []).append((line, n["id"]))
                self.labels.setdefault(n["label"], n["id"])
            elif line == 1 and n["label"] == Path(n.get("source_file") or "-").name:
                self.files[n["source_file"]] = n["id"]

    def node(self, key: str, label: str, file: str, line: int) -> str:
        ident = "link_" + re.sub(r"\W+", "_", key).strip("_").lower()
        if ident not in self.ids:
            self.ids.add(ident)
            self.graph["nodes"].append({
                "id": ident, "label": label, "norm_label": label.lower(), "file_type": "code", "_origin": "semantic",
                "_callable": label.endswith("()"), "source_file": file, "source_location": f"L{line}"})
        return ident

    def edge(self, source: str | None, target: str | None, relation: str, file: str, line: int):
        if source and target and source != target and (source, target, relation) not in self.seen:
            self.seen.add((source, target, relation))
            self.graph["links"].append({
                "source": source, "target": target, "relation": relation, "context": "link", "_origin": "semantic",
                "confidence": "EXTRACTED", "confidence_score": 1.0, "weight": 1.0, "source_file": file, "source_location": f"L{line}"})

    def owner(self, file: str, lines: list[str], line: int) -> str | None:
        """The function a line belongs to: the nearest one above it that is indented less."""
        def indent(n):
            return len(lines[n - 1]) - len(lines[n - 1].lstrip())
        for start, ident in sorted(self.code.get(file, []), reverse=True):
            if start == line or start < line and indent(start) < indent(line):
                return ident
        return self.files.get(file)


def add_links(graph: dict) -> Links:
    links = Links(graph)
    known: dict[str, str] = {}
    bodies: dict[str, tuple[str, str, int]] = {}
    loose = []

    # Database. A function defined again in a later migration replaces the earlier one.
    for file, text in files("supabase/migrations/*.sql"):
        text = re.sub(r"--[^\n]*", lambda m: " " * len(m[0]), text)
        for m in re.finditer(r"^(create (?:or replace )?(function|table|view|trigger|policy)|alter table) ([\w.]+)", text, re.M):
            kind, name = m[2], m[3]
            end = text.find(";", m.end())
            if kind == "function":
                end = text.find("$$;", text.find("$$", m.end()) + 2)
            item = (file, text[m.start():end], text.count("\n", 0, m.start()) + 1)
            if kind in ("trigger", "policy"):
                table = re.search(r"\bon " + NAME, item[1])
                name = f"{kind} {name} on {table[1]}" if table else f"{kind} {name}"
            if kind:
                bodies[name] = item
            else:
                loose.append((name, item))
    for name, (file, body, line) in bodies.items():
        known[name] = links.node("db " + name, name + ("()" if re.match(r"create (or replace )?function", body) else ""), file, line)

    def refer(owner_of, file: str, text: str, first: int = 1):
        for m in re.finditer(NAME, text):
            line = text.count("\n", 0, m.start()) + first
            if m[1] not in known:
                if m[1].startswith("worker_api.") or f"function {m[1]}" in text or f"from {m[1]}" in text:
                    links.missing.add(f"{file}:{line} {m[1]}")
                continue
            called = bodies[m[1]][1].split("(")[0].find("function") > 0
            links.edge(owner_of(line), known[m[1]], "calls" if called else "references", file, line)

    def channels(owner_of, file: str, text: str, first: int = 1):
        for m in re.finditer(r"""['"](verity_(?:prepare|load|outbox))['"]""", text):
            line = text.count("\n", 0, m.start()) + first
            links.edge(owner_of(line), links.node("channel " + m[1], "channel " + m[1], file, line), "references", file, line)

    for name, (file, body, line) in [*bodies.items(), *loose]:
        if name in known:
            refer(lambda _, n=name: known[n], file, body, line)
            channels(lambda _, n=name: known[n], file, body, line)

    # Workers: names written out, names passed to a small helper as text, channels, and jobs started in the sandbox.
    short = {n.split(".")[1]: n for n in known if n.startswith("worker_api.")}
    for file, text in files("worker/verity_worker/**/*.py"):
        lines = text.split("\n")
        owner = lambda line, f=file, ls=lines: links.owner(f, ls, line)  # noqa: E731
        refer(owner, file, text)
        channels(owner, file, text)
        for m in re.finditer(r'"(\w+)"', text):
            line = text.count("\n", 0, m.start()) + 1
            if m[1] in short:
                links.edge(owner(line), known[short[m[1]]], "calls", file, line)
        for m in re.finditer(r'"(\w+\.py)"', text):
            line = text.count("\n", 0, m.start()) + 1
            links.edge(owner(line), links.files.get(f"worker/verity_worker/prepare/jobs/{m[1]}"), "references", file, line)

    # API: SQL in the services, then each route and the service method behind it.
    for file, text in files("backend/Verity.Api/**/*.cs"):
        lines = text.split("\n")
        refer(lambda line, f=file, ls=lines: links.owner(f, ls, line), file, re.sub(r"//[^\n]*", lambda m: " " * len(m[0]), text))
    routes: dict[tuple[str, str], str] = {}
    for file, text in files("backend/Verity.Api/**/*.cs"):
        groups = {"app": "", **dict(re.findall(r'(\w+) = app\.MapGroup\("([^"]+)"', text))}
        found = list(re.finditer(r'(\w+)\.Map(Get|Post|Put|Patch|Delete)\("([^"]*)"', text))
        for m, following in zip(found, [*found[1:], None]):
            body, line = text[m.start():following.start() if following else len(text)], text.count("\n", 0, m.start()) + 1
            path = re.sub(r"\{[^}]*\}", "{}", (groups[m[1]] + m[3]).rstrip("/"))
            label = f"{m[2].upper()} {path}"
            routes[m[2].upper(), path] = route = links.node("route " + label.replace("{}", "x"), label, file, line)
            links.edge(links.files.get(file), route, "contains", file, line)
            hits = [links.labels.get(f"{kind}.{method}()") for kind, name in re.findall(r"\b([A-Z]\w+) (\w+)(?=[,)])", body)
                    for method in re.findall(rf"\b{name}\.(\w+)\(", body)]
            for hit in filter(None, hits):
                links.edge(route, hit, "calls", file, line)

    # Website: every address it calls. `/api/batches/${path}` is a helper, so its callers' own addresses are read instead.
    for file, text in files("frontend/src/app/**/*.ts"):
        lines = text.split("\n")
        prefix = re.search(r"`(/api/[\w/]+/)\$\{path\}`", text)
        for m in re.finditer(r"""([`'])(/api/[^`'\n]*|\$\{\w+\}/[^`'\n]+)\1""", text):
            address = m[2]
            if address == "/api/" or prefix and address.endswith("${path}") or address[0] == "$" and not prefix:
                continue
            verbs = r"\.http\.(get|post|put|patch|delete)\b|\.(send)\b"
            call = re.search(verbs, text[text.rfind(";", 0, m.start()) + 1:m.start()]) or re.search(verbs, text[m.end():m.end() + 100])
            verb = "GET" if not call else "POST" if call[2] else call[1].upper()
            path = re.sub(r"\$\{[^}]*\}", "{}", (prefix[1] if address[0] == "$" else "") + address).split("?")[0]
            line = text.count("\n", 0, m.start()) + 1
            if (verb, path) in routes:
                called = call or text[:m.start()].endswith("fetch(")
                links.edge(links.owner(file, lines, line), routes[verb, path], "calls" if called else "references", file, line)
            else:
                links.missing.add(f"{file}:{line} {verb} {path}")
    return links


def refresh() -> None:
    # From nothing every time, so the map is the same on every computer. Graphify remembers options from earlier runs.
    for name in ("graph.json", "manifest.json", ".graphify_build.json"):
        (GRAPH.parent / name).unlink(missing_ok=True)
    if graphify("update", "."):
        sys.exit("Graphify couldn't build the graph.")
    graph = json.loads(GRAPH.read_text(encoding="utf-8"))
    links = add_links(graph)
    GRAPH.write_text(json.dumps(graph, ensure_ascii=False), encoding="utf-8")
    if graphify("cluster-only", ".", "--no-label"):
        sys.exit("Graphify couldn't write its report.")
    (GRAPH.parent / "cache/stat-index.json").unlink(missing_ok=True)  # file hashes, which the secret scan takes for keys
    kept = json.loads(GRAPH.read_text(encoding="utf-8"))["links"]
    ends = {(e["source"], e["target"]) for e in kept} | {(e["target"], e["source"]) for e in kept}
    # The first approval, from the page to the check that starts the cleaning. If a link is gone, the map can't be trusted.
    path = ["link_route_post_api_batches_x_plan", links.labels.get("PlanService.DecideAsync()"), "link_db_app_decide_plan", "link_db_app_approvals"]
    assert all(pair in ends for pair in zip(path, path[1:])), "the approval path isn't in the graph"
    assert ("link_db_worker_api_advance_run", "link_db_app_plan_approval") in ends, "the approval check isn't in the graph"
    print(f"Added {len(links.seen)} links Graphify can't see. Names with no match: {len(links.missing)}")
    print(*sorted(links.missing), sep="\n")


if __name__ == "__main__":
    if sys.argv[1:] == ["refresh"]:
        refresh()
    elif sys.argv[1:]:
        sys.exit(graphify(*sys.argv[1:]))
    else:
        print(__doc__)
