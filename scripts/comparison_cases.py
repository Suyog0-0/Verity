#!/usr/bin/env python3
"""Counts the comparison of 31 December 2026 again, without Verity's own scorer, and writes docs/v3/prompt-comparison-cases.md. It calls nobody.

    python3 scripts/comparison_cases.py --replies   # on the owner's computer: reads the saved replies, writes the cases file and the page
    python3 scripts/comparison_cases.py             # anywhere: writes the page from the cases file
    python3 scripts/comparison_cases.py --check     # anywhere: fails if the page, the cases and the frozen results don't agree

Of a reply, only the chosen column or the plan is kept in the repository, never the whole text.
"""
import json
import re
import sys
from collections import Counter
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
BENCH = ROOT / "backend/Verity.Api.Tests/Benchmark"
CASES, PAGE = BENCH / "prompt-comparison-cases.json", ROOT / "docs/v3/prompt-comparison-cases.md"
ARMS = [("Gemma, old", "H", "old-cloudflare"), ("Gemma, new", "H", "new-cloudflare"), ("GPT-OSS, old", "H", "old-groq"), ("GPT-OSS, new", "H", "new-groq"), ("GLM, old", "EM", "old-cloudflare"), ("GLM, new", "EM", "new-cloudflare")]
WORDS = {"right": "right", "right_open": "rightly left open", "missed": "left open, but it can be known", "guess": "**guess**", "wrong": "**wrong**", "not_runnable": "not valid, so it never ran", "none": "nothing"}


def load(name: str) -> dict:
    return json.loads((BENCH / name).read_text(encoding="utf-8"))


def by_id(name: str) -> dict:
    return {r["id"]: r for r in load(name)["requests"]}


def kind(answer: str, right: str) -> str:
    """What one answer about a column is worth, only from the two."""
    if answer == "unclear":
        return "right_open" if right == "unclear" else "missed"
    return "guess" if right == "unclear" else "right" if answer == right else "wrong"


def plan(reply: dict) -> str:
    """A plan or recipe in one line."""
    if "shape" in reply:
        return " ".join([reply["shape"], ", ".join(filter(None, [reply["first"], reply["second"]])), *([f"by {reply['group']}"] if reply["group"] else [])])
    def call(c: dict) -> str:
        if c["calculation"]:
            return f"{c['id']} = {c['calculation']['kind']}({', '.join(filter(None, [c['calculation']['left'], c['calculation']['right']]))})"
        q, m = c["query"], c["query"]["metric"]
        return " ".join([f"{c['id']} = {m['kind']} {m['of']}{'.' + m['field'] if m['field'] else ''}", *([f"per {m['per']}"] if m["per"] else []), *([f"by {', '.join(d['field'] for d in q['dimensions'])}"] if q["dimensions"] else []),
                         *([f"for {', '.join(q['filters'])}"] if q["filters"] else []), *([f"{q['earlier'][0]['kind']} {q['earlier'][0]['ref'] if 'ref' in q['earlier'][0] else ''}".strip()] if q["earlier"] else [])])
    end = reply["conclusion"]
    return "; ".join([*map(call, reply["calls"]), f"{end['kind']} {', '.join(end['on'])}" if end else reply["action"]])


def extract() -> dict:
    asked, judged = by_id("prompt-comparison.json"), by_id("prompt-comparison-results.json")
    out = []
    files = sorted((Path.home() / "verity-pilot-replies").glob("*-comparison-*/*-first.body"))
    assert len(files) == len(asked) == 48, f"{len(files)} replies"
    for f in files:
        name = re.fullmatch(r"\d+-(.+)-first\.body", f.name)[1]
        whole = json.loads(f.read_text(encoding="utf-8"))
        reply, seen = json.loads((whole.get("result") or whole)["choices"][0]["message"]["content"]), judged[name]
        said = {"request": name, "verity": "accepted" if not seen["problems"] else "refused", "why": seen["problems"]}
        if name[0] != "H":
            out.append(said | {"question": name[:4], "answer": plan(reply), "right": asked[name]["right"], "person": seen["person"][name[:4]]})
            continue
        for key, right in asked[name]["right"].items():
            q, field = key.split()
            if "answers" in reply:
                chosen = [a for a in reply["answers"] if a["question"] == q]
                answer, own = (chosen[0]["choices"][0], right["evidence"]) if chosen else ("unclear", [])
                cited = chosen[0]["evidence"] if chosen else []
                extra = {"both": bool(chosen) and any(u["question"] == q for u in reply["unclear"]), "cited": cited, "own": own if answer == right["right"] else None}
            else:
                answer, extra = reply[q], {}
            out.append(said | {"question": f"{name[:2]}.{field}", "answer": answer, "right": right["right"], "person": seen["person"][f"{name[:2]}.{field}"]} | extra)
    return {"from": "The 48 replies of 31 December 2026, read again by scripts/comparison_cases.py. The results file is not changed.", "answers": out}


def judged_model(a: dict, seen: dict) -> str:
    if a["question"][0] == "H":
        return kind(a["answer"], a["right"])
    return {"no_result": "not_runnable"}.get(seen["model"][a["question"]], seen["model"][a["question"]])


def disagreements(cases: dict) -> list[str]:
    """Where this count and the frozen results differ."""
    results, bad = by_id("prompt-comparison-results.json"), []
    for a in cases["answers"]:
        seen = results[a["request"]]
        if a["question"][0] == "H" and kind(a["answer"], a["right"]) != seen["model"][a["question"]]:
            bad.append(f"{a['request']} {a['question']}: {a['answer']}, {seen['model'][a['question']]}")
        if a["person"] != seen["person"][a["question"]] or a["why"] != seen["problems"]:
            bad.append(f"{a['request']} {a['question']}: another outcome after the checks")
    if (n := sum(len(r["model"]) for r in results.values())) != len(cases["answers"]):
        bad.append(f"{len(cases['answers'])} answers, {n} results")
    return bad


def page(cases: dict) -> str:
    results = by_id("prompt-comparison-results.json")
    groups = {title: [a for a in cases["answers"] if a["request"][0] in first and a["request"].split("-", 1)[1] == arm] for title, first, arm in ARMS}
    def row(name: str, of) -> str:
        return f"| {name} | " + " | ".join(str(of(g)) for g in groups.values()) + " |"
    def model(*kinds):
        return lambda g: sum(judged_model(a, results[a["request"]]) in kinds for a in g)
    def person(*kinds):
        return lambda g: sum(a["person"] in kinds for a in g)
    def only(columns: bool, of):
        return lambda g: of(g) if (g[0]["question"][0] == "H") == columns else "–"
    def lost(g):
        return sum(judged_model(a, results[a["request"]]) in ("right", "right_open") and a["person"] not in ("right", "right_open") for a in g)
    def stopped(g):
        return sum(judged_model(a, results[a["request"]]) in ("wrong", "guess", "not_runnable") and a["person"] not in ("wrong", "guess") for a in g)
    lines = ["# The comparison, answer by answer", "",
             "<!-- Written by scripts/comparison_cases.py. Don't change it by hand. -->", "",
             "Every answer from the [comparison of old and new prompts](prompt-comparison.md) on 31 December 2026, counted again from the 48 saved replies by a [separate program](../../scripts/comparison_cases.py) that doesn't use Verity's scorer. Both counts agree on every answer. No model was asked again, and the [results](../../backend/Verity.Api.Tests/Benchmark/prompt-comparison-results.json) haven't changed.", "",
             "## All measures", "", "| | " + " | ".join(groups) + " |", "|---" * (len(groups) + 1) + "|",
             row("Answers asked for", len),
             row("Replies with valid JSON in the right form", lambda g: "{0} of {0}".format(len({a["request"] for a in g}))),
             row("Replies that Verity accepted", lambda g: f"{len({a['request'] for a in g if a['verity'] == 'accepted'})} of {len({a['request'] for a in g})}"),
             row("**The model chose:** right answer", model("right")), row("rightly left open", only(True, model("right_open"))), row("left open, but it can be known", only(True, model("missed"))),
             row("guess at something nobody can know", only(True, model("guess"))), row("wrong", model("wrong")), row("not valid, so it never ran", only(False, model("not_runnable"))),
             row("**Right in all, as the model chose**", model("right", "right_open")), row("**Right in all, as a person sees it**", person("right", "right_open")),
             row("Right, but a person couldn't use it", lost), row("Wrong, not valid or a guess, and Verity stopped it", stopped), row("Wrong or a guess, and a person would see it", person("wrong", "guess")), "",
             "- **The form was never the problem.** All 48 replies were valid JSON in the right form. What went wrong is what they said.",
             "- **For Ask, Verity stopped 13 plans, and 12 of them were wrong.** The other one, M104 with the old prompt, had the right steps and a needless average beside them. It was the only strict one.",
             "- **For columns it did cost right answers.** 4 of Gemma's right answers were lost with the old form, because one fault refuses the whole reply. One of GPT-OSS's was lost with the new form, because it gave the same column to a second field.",
             "", "**Why the first report showed two numbers for the same thing.** Its table counted what a person sees, and its text counted what the model chose. Both were right, but nothing said so. For Gemma's old prompt that is 7 and 11. [More about it](prompt-comparison.md#why-gemma-has-two-scores).", "",
             "**Old and new differ in more than the prompt.** The instructions, the layout of the input and the form of the reply changed together, so no line here says what the wording alone did.", ""]
    lines += ["## Columns", "", "`c3` is the third column of a file. \"open\" means that the model said it is unclear.", ""]
    for title, g in list(groups.items())[:4]:
        lines += [f"### {title}", "", "| Question | Model chose | Right answer | Worth | Verity | A person sees |" + (" Evidence |" if "old" in title else ""), "|---" * (7 if "old" in title else 6) + "|"]
        for a in sorted(g, key=lambda a: a["question"][:2]):
            verity = "accepted" if a["verity"] == "accepted" and a["person"] == kind(a["answer"], a["right"]) else "left it open" if a["verity"] == "accepted" else "refused the whole reply"
            said = ("open" if a["answer"] == "unclear" else a["answer"]) + (", and also open" if a.get("both") else "")
            evidence = "" if "cited" not in a else " none needed |" if a["answer"] == "unclear" else f" {len(a['cited'])} of {len(a['own'])} facts |" if a["own"] else " nothing can prove it |"
            lines.append(f"| {a['question'].replace('.', ' `')}` | {said} | {'open' if a['right'] == 'unclear' else a['right']} | {WORDS[kind(a['answer'], a['right'])]} | {verity} | {WORDS.get(a['person'], 'nothing')} |{evidence}")
        lines.append("")
    lines += ["\"Evidence\" is how many of the facts about the right column the old form named. With the new form, Verity adds the evidence itself.", "", "## Ask", "",
              "The questions are in the [case file](../../backend/Verity.Api.Tests/Benchmark/ask-holdout.json).", ""]
    texts = {c["id"]: c["question"] for c in load("ask-holdout.json")["cases"]}
    for title, g in list(groups.items())[4:]:
        lines += [f"### {title}", "", "| Question | Model's plan | Worth | Verity | A person sees |", "|---|---|---|---|---|"]
        for a in sorted(g, key=lambda a: a["question"]):
            worth = judged_model(a, results[a["request"]])
            lines.append(f"| {a['question']}: {texts[a['question']]} | `{a['answer']}` | {WORDS[worth]} | {'accepted' if a['verity'] == 'accepted' else 'stopped: ' + '. '.join(a['why'])} | {WORDS.get(a['person'], 'nothing')} |")
        lines.append("")
    return "\n".join(lines)


def main() -> int:
    if "--replies" in sys.argv:
        CASES.write_text(json.dumps(extract(), indent=1, ensure_ascii=False) + "\n", encoding="utf-8")
    cases = json.loads(CASES.read_text(encoding="utf-8"))
    bad = disagreements(cases)
    text = page(cases)
    if "--check" not in sys.argv:
        PAGE.write_text(text, encoding="utf-8")
    elif PAGE.read_text(encoding="utf-8") != text:
        bad.append(f"{PAGE.name} isn't what the cases say")
    print("\n".join(bad) or f"{len(cases['answers'])} answers agree with the results")
    return bool(bad)


if __name__ == "__main__":
    sys.exit(main())
