"""The one framework candidate for a third arm of docs/v3/prompt-comparison.md. FROZEN BEFORE ANY REPLY, and only sent if the new prompts don't help enough.

    cd worker && uv run python ../experiments/v3-frameworks/candidate.py          checks candidate.json
    cd worker && uv run python ../experiments/v3-frameworks/candidate.py write    writes it

LangChain's few-shot template turns the examples of the new prompts into turns of a conversation, before the real input. Nothing else of LangChain takes part: no agent, no parser, no second request.
langchain-core is there already, because LangGraph needs it. The last message, the form, the model and the settings are those of the new prompt in prompt-comparison.json.
"""
import hashlib, json, os, sys
from pathlib import Path

for name in ("LANGSMITH_TRACING", "LANGCHAIN_TRACING_V2"):
    os.environ[name] = "false"
from langchain_core.prompts import ChatPromptTemplate, FewShotChatMessagePromptTemplate

HERE = Path(__file__).parent
FILE = HERE / "candidate.json"


def parts(text):
    return json.dumps({"question": [dict(zip(("kind", "is"), p.split())) for p in text.split(", ")]}, separators=(",", ":"))


def recipe(shape, first, second=None, group=None):
    return json.dumps({"version": 1, "shape": shape, "first": first, "second": second, "group": group}, separators=(",", ":"))


def columns(dataset, facts, questions):
    return json.dumps([{"dataset": dataset, "columns": facts, "questions": {q: {"field": f, "choices": c} for q, (f, c) in questions.items()}}], separators=(",", ":"))


# The examples that the new prompts describe in words, written out. None is a case of any test
EXAMPLES = {
    "ask-recipe-2": [
        (parts("measure average, field age, record customers, link by, group gender"), recipe("show", "average_age", None, "gender")),
        (parts("link whether, record customers, compare more, link than, record policies"), recipe("is_more", "count_customers", "count_policies")),
        (parts("measure share, record policies, filter a1"), recipe("share", "count_policies")),
        (parts("link which, group gender, link with, compare lowest, record policies, link its, measure average, field age"), recipe("at_lowest", "count_policies", "average_age", "gender")),
    ],
    "cleaning-columns-2": [
        (columns("claims", {"c8": ["The name of c8 is about status"], "c9": ["The name of c9 is about note"]}, {"q1": ("status", ["c8", "c9"])}), '{"q1":"c8"}'),
        (columns("claims", {"c2": ["The name of c2 is about amount"], "c3": ["The name of c3 is about amount"]}, {"q1": ("amount", ["c2", "c3"])}), '{"q1":"unclear"}'),
        (columns("policies", {"c5": ["The name of c5 is about colour"]}, {"q1": ("premium", ["c5"])}), '{"q1":"unclear"}'),
    ],
}


def messages(prompt):
    """The conversation up to the real input, which follows as the last message of the person."""
    text = (HERE / f"../../backend/Verity.Api.Tests/Benchmark/{prompt}.md").read_text()
    system = text[: text.index("\n# Examples")].strip() + "\n"
    shots = FewShotChatMessagePromptTemplate(example_prompt=ChatPromptTemplate.from_messages([("human", "{input}"), ("ai", "{output}")]), examples=[{"input": i, "output": o} for i, o in EXAMPLES[prompt]])
    made = ChatPromptTemplate.from_messages([("system", "{system}"), shots]).format_messages(system=system)
    return [{"role": {"system": "system", "human": "user", "ai": "assistant"}[m.type], "content": m.content} for m in made]


now = {"status": "UNEXECUTED: no model has seen it", "requests_at_most": 24, "arms": {p: messages(p) for p in EXAMPLES}}
now["sha256"] = {p: hashlib.sha256(json.dumps(m, ensure_ascii=False, separators=(",", ":")).encode()).hexdigest() for p, m in now["arms"].items()}
if sys.argv[1:] == ["write"]:
    FILE.write_text(json.dumps(now, indent=1, ensure_ascii=False) + "\n")
assert json.loads(FILE.read_text()) == now, "candidate.json is out of date"
# The same by hand. If these are equal, the framework adds no information, only a way to write it
for prompt, made in now["arms"].items():
    assert made[1:] == [m for i, o in EXAMPLES[prompt] for m in ({"role": "user", "content": i}, {"role": "assistant", "content": o})]
print({p: (len(m), sum(len(x["content"]) for x in m), now["sha256"][p][:12]) for p, m in now["arms"].items()})
