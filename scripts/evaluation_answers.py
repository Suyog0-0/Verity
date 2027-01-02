#!/usr/bin/env python3
"""Counts the evaluation of 2 January 2027 again, without Verity's own scorer, and writes docs/v3/next-evaluation-answers.md. It calls nobody.

    python3 scripts/evaluation_answers.py --replies RECORD...   # on the owner's computer: writes the results from the saved replies and the run's records
    python3 scripts/evaluation_answers.py                    # anywhere: writes the page from the results
    python3 scripts/evaluation_answers.py --check            # anywhere: fails if plan, cases, results and page don't agree

Of a reply, only the chosen columns are kept in the repository, never the whole text.
"""
import json
import re
import sys
from hashlib import sha256
from pathlib import Path
from statistics import median

ROOT = Path(__file__).resolve().parent.parent
BENCH, DOCS = ROOT / "backend/Verity.Api.Tests/Benchmark", ROOT / "docs/v3"
RESULTS, PAGE = BENCH / "next-evaluation-results.json", DOCS / "next-evaluation-answers.md"
PLAN, CASES = "next-evaluation-5.json", "columns-holdout-5.json"
PLAN_SHA = "1004710f2b4ee270955a2eff775df8988c3b05315fa2dd92728de57128b5d308"
ARMS = {"now-cloudflare": "Gemma, now", "context-cloudflare": "Gemma, context", "turns-cloudflare": "Gemma, examples", "thinking-cloudflare": "Gemma, reasoning", "now-groq": "GPT-OSS, now", "context-groq": "GPT-OSS, context"}
WORDS = {"right": "right", "right_open": "rightly open", "missed": "missed", "guess": "**guess**", "wrong": "**wrong**"}


def load(name: str) -> dict:
    return json.loads((BENCH / name).read_text(encoding="utf-8"))


def sheet() -> tuple[dict, dict]:
    """What a model is told about each column, and the choices of each question, from the page the reviewers used."""
    said, choices, case = {}, {}, ""
    for line in (DOCS / "case-review-sheet.md").read_text(encoding="utf-8").splitlines():
        if m := re.match(r"### (P\d+): ", line):
            case = m[1]
        elif case and (m := re.match(r"\| (c\d+) \| (.+) \|", line)):
            said[case, m[1]] = m[2].replace(m[1], "it")
        elif case and (m := re.match(r"\| `(\w+)` \| (.+?) \| \|", line)):
            choices[case, m[1]] = m[2].split(", ")
    return said, choices


def kind(answer: str, right: str) -> str:
    """What one answer is worth, only from the two."""
    if answer == "unclear":
        return "right_open" if right == "unclear" else "missed"
    return "guess" if right == "unclear" else "right" if answer == right else "wrong"


def marks(case: str, answers: dict, truth: dict, said: dict, choices: dict) -> tuple[dict, dict]:
    """The model's own choice, and what is left for a person: a column chosen twice, or one that reads like another choice, becomes an open question."""
    model, person = {}, {}
    for field, a in answers.items():
        assert a == "unclear" or a in choices[case, field], f"{case}.{field}: {a} isn't a choice"
        open_again = a != "unclear" and (list(answers.values()).count(a) > 1 or any(c != a and said[case, c] == said[case, a] for c in choices[case, field]))
        model[field], person[field] = kind(a, truth[case][field]), kind("unclear" if open_again else a, truth[case][field])
    return model, person


def extract(records: list[str]) -> dict:
    lines = [json.loads(line) for record in records for line in Path(record).read_text(encoding="utf-8").splitlines()]
    of = {what: {o["id"]: o for o in lines if o["what"] == what} for what in ("sent", "reply", "judged")}
    texts = {re.fullmatch(r"\d+-(.+)-first\.txt", f.name)[1]: f for f in (Path.home() / "verity-pilot-replies").glob("2027*-comparison-*/*-first.txt")}
    out, not_sent = [], []
    for asked in load(PLAN)["requests"]:
        if (name := asked["id"]) not in of["sent"]:
            not_sent.append(name)
            continue
        sent, reply, judged = of["sent"][name], of["reply"].get(name, {}), of["judged"].get(name, {})
        row = {"id": name, "sha256": asked["sha256"], "at": sent["at"][:19] + "Z", "status": reply.get("status"), "seconds": reply.get("seconds"), "end": reply.get("end"), "tokens_in": reply.get("tokensIn"),
               "tokens_out": reply.get("tokensOut"), "reasoning_tokens": reply.get("reasoningTokens"), "neurons": reply.get("neurons"), "right_form": judged.get("structured"), "problems": judged.get("problems")}
        if judged.get("structured"):
            said = json.loads(texts[name].read_text(encoding="utf-8"))
            case = name.split("-")[0]
            row |= {"answers": {k.split(" ")[1]: said[k.split(" ")[0]] for k in asked["right"]}, "model": {k.removeprefix(case + "."): v for k, v in judged["chosen"].items()}, "person": {k.removeprefix(case + "."): v for k, v in judged["product"].items()}}
        out.append(row)
    return {"played": f"{out[0]['at']} to {max(r['at'] for r in out)}. Each request once, none again. The replies themselves stay on the owner's computer.", "plan": {PLAN: PLAN_SHA}, "cases": load(PLAN)["cases"],
            "words": "answers: the column the model chose. model: what that choice is worth. person: what somebody would see after Verity's checks. right_open: rightly left open. missed: left open, but it can be known. guess: an answer to what nobody can know.",
            "not_sent": not_sent, "requests": out}


def disagreements(results: dict) -> list[str]:
    """Where this count, the program's own marks and the frozen plan differ."""
    bad = [f"{name} isn't the frozen one" for name, sha in ((PLAN, PLAN_SHA), *load(PLAN)["cases"].items()) if sha256((BENCH / name).read_bytes()).hexdigest() != sha]
    truth, (said, choices) = {c["id"]: c["truth"] for c in load(CASES)["cases"]}, sheet()
    asked, seen = {r["id"]: r for r in load(PLAN)["requests"]}, [r["id"] for r in results["requests"]]
    if sorted(seen + results["not_sent"]) != sorted(asked):
        bad.append(f"{len(seen)} requests sent and {len(results['not_sent'])} not, {len(asked)} frozen")
    for r in results["requests"]:
        case = r["id"].split("-")[0]
        if r["sha256"] != asked[r["id"]]["sha256"] or {k.split(" ")[1]: v["right"] for k, v in asked[r["id"]]["right"].items()} != {f: truth[case][f] for f in r.get("answers", {})}:
            bad.append(f"{r['id']}: another request or another right answer")
        elif marks(case, r["answers"], truth, said, choices) != (r["model"], r["person"]):
            bad.append(f"{r['id']}: counted differently")
    return bad


def page(results: dict) -> str:
    truth, names = {c["id"]: c["truth"] for c in load(CASES)["cases"]}, {(c["id"], f"c{i}"): n for c in load(CASES)["cases"] for i, (n, _) in enumerate(c["columns"], 1)}
    by = {r["id"]: r for r in results["requests"]}
    arms = {arm: title for arm, title in ARMS.items() if any(name.endswith("-" + arm) for name in by)}
    cases = list(dict.fromkeys(r["id"].split("-")[0] for r in load(PLAN)["requests"]))
    def total(arm: str, measure: str, *kinds: str) -> int:
        return sum(v in kinds for c in cases for v in by[f"{c}-{arm}"][measure].values())
    def row(name: str, of) -> str:
        return f"| {name} | " + " | ".join(str(of(arm)) for arm in arms) + " |"
    def every(arm: str, what: str) -> list:
        return [by[f"{c}-{arm}"][what] for c in cases]
    def passed(arm: str) -> str:
        return "**Pass**" if total(arm, "person", "right") >= 23 and not total(arm, "person", "wrong", "guess") and not any(by[f"{c}-{arm}"]["problems"] for c in cases) else "Fail"
    head = ["| | " + " | ".join(arms.values()) + " |", "|---" * (len(arms) + 1) + "|"]
    lines = ["# The next evaluation, answer by answer", "", "<!-- Written by scripts/evaluation_answers.py. Don't change it by hand. -->", "",
             "Every answer to the 33 questions of the [evaluation of 2 January 2027](next-evaluation-results.md), counted again from the saved replies by a [separate program](../../scripts/evaluation_answers.py) that doesn't use Verity's scorer. Both counts agree on every answer. The [results as data](../../backend/Verity.Api.Tests/Benchmark/next-evaluation-results.json) hold no whole reply.", "",
             "## Every arm", "", *([f"**Not complete: {len(results['not_sent'])} of the 60 requests were never sent,** and those arms aren't shown. [Why](next-evaluation-results.md#why-gpt-oss-has-no-result)", ""] if results["not_sent"] else []), *head, row("Requests", lambda a: len(cases)), row("Replies in the right form", lambda a: sum(bool(by[f"{c}-{a}"]["right_form"]) for c in cases)),
             row("Replies that Verity refused", lambda a: sum(bool(by[f"{c}-{a}"]["problems"]) for c in cases)),
             *(row(title, lambda a, m=m, k=k: total(a, m, *k)) for title, m, k in [
                 ("**Right for a person, of 25**", "person", ["right"]), ("Missed, of 25", "person", ["missed"]), ("Wrong column", "person", ["wrong"]), ("Guess at one of the 8", "person", ["guess"]), ("Rightly left open, of 8", "person", ["right_open"]),
                 ("Right, chosen by the model", "model", ["right"]), ("Wrong column, chosen by the model", "model", ["wrong"]), ("Guess by the model", "model", ["guess"])]),
             row("**Result**", passed), row("Tokens in", lambda a: f"{sum(every(a, 'tokens_in')):,}"), row("Tokens out, with reasoning", lambda a: f"{sum(every(a, 'tokens_out')):,}"), row("Longest reply, in tokens", lambda a: f"{max(every(a, 'tokens_out')):,}"),
             row("Neurons", lambda a: f"{sum(every(a, 'neurons')):.1f}" if all(every(a, "neurons")) else "–"), row("Seconds for a reply, middle and longest", lambda a: f"{median(every(a, 'seconds')):.1f} and {max(every(a, 'seconds')):.1f}"), "",
             "A pass needs at least 23 right, and no wrong column, no guess and no refused reply. The evidence under each answer comes from Verity, not from the model, and always belongs to the chosen column. So no arm could fail or shine there.", "",
             "## Every question", "", "Where Verity's checks changed the model's choice, both are shown: first the model, then what a person sees.", ""]
    for case in cases:
        lines += [f"### {case}", "", "| Field | Right | " + " | ".join(arms.values()) + " |", "|---" * (len(arms) + 2) + "|"]
        for field in by[f"{case}-now-cloudflare"]["answers"]:
            right = truth[case][field]
            cells = []
            for arm in arms:
                r = by[f"{case}-{arm}"]
                a, m, p = r["answers"][field], r["model"][field], r["person"][field]
                cells.append(f"{'open' if a == 'unclear' else a}, {WORDS[m]}" + (f" → {WORDS[p]}" if p != m else ""))
            lines.append(f"| `{field}` | {'nobody can tell' if right == 'unclear' else f'{right} “{names[case, right]}”'} | " + " | ".join(cells) + " |")
        lines.append("")
    return "\n".join(lines)


if __name__ == "__main__":
    if sys.argv[1:2] == ["--replies"]:
        RESULTS.write_text(json.dumps(extract(sys.argv[2:]), indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
    found = load(RESULTS.name)
    problems = disagreements(found)
    if not problems and sys.argv[1:] == ["--check"] and PAGE.read_text(encoding="utf-8") != page(found):
        problems.append("the page is older than the results")
    if problems:
        sys.exit("\n".join(problems))
    if sys.argv[1:] != ["--check"]:
        PAGE.write_text(page(found), encoding="utf-8")
    print(f"{len(found['requests'])} requests, {sum(len(r['answers']) for r in found['requests'])} answers, no difference")
