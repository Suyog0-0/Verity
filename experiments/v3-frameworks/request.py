"""What LangChain's own provider class would send, next to what Verity sends. No network: a stand-in takes the request and gives back an invented reply.

    python request.py        needs langchain-core==1.9.8 and langchain-openai==1.8.11, see README.md
"""
import json, os
from pathlib import Path

for name in ("LANGSMITH_TRACING", "LANGCHAIN_TRACING_V2"):
    os.environ[name] = "false"
import httpx
from langchain_core.prompts import ChatPromptTemplate
from langchain_openai import ChatOpenAI

HERE = Path(__file__).parent
CASES = json.loads((HERE / "cases.json").read_text())
ARMS = json.loads((HERE / "candidate-2.json").read_text())["arms"]
PROMPTS = {p: (HERE / f"../../backend/Verity.Api/Prompts/{p}.md").read_text() for p in ARMS}
MODEL, MOST = "openai/gpt-oss-120b", 800
sent, answers = [], []


def stand_in(request):
    sent.append((dict(request.headers), json.loads(request.content)))
    status, text = answers.pop(0)
    return httpx.Response(status, json={"id": "1", "object": "chat.completion", "created": 0, "model": MODEL, "choices": [{"index": 0, "finish_reason": "stop", "message": {"role": "assistant", "content": text}}],
                                        "usage": {"prompt_tokens": 1, "completion_tokens": 1, "total_tokens": 2}} if status == 200 else {"error": {"message": "busy"}})


def model(**more):
    return ChatOpenAI(model=MODEL, api_key="not-a-key", base_url="http://127.0.0.1:1/v1", temperature=0, max_completion_tokens=MOST, http_client=httpx.Client(transport=httpx.MockTransport(stand_in)), **more)


def verity(messages, form):
    return {"model": MODEL, "messages": messages, "response_format": {"type": "json_schema", "json_schema": {"name": "reply", "strict": True, "schema": form}}, "max_completion_tokens": MOST, "temperature": 0, "stream": False}


def differs(a, b, at=""):
    if isinstance(a, dict) and isinstance(b, dict):
        return [d for k in sorted(a.keys() | b.keys()) for d in differs(a.get(k, "nothing"), b.get(k, "nothing"), f"{at}.{k}".strip("."))]
    return [] if a == b else [f"{at}: {json.dumps(a)[:70]} -> {json.dumps(b)[:70]}"]


found = {}
for case in CASES:
    prompt = "cleaning-columns-2" if case["prompt"].startswith("cleaning") else "ask-recipe-2"
    fine = next(r["text"] for r in case["replies"] if r["fine"])
    for arm, turns in (("template", []), ("examples as turns", ARMS[prompt][1:])):
        kinds = {"user": "human", "assistant": "ai"}
        template = ChatPromptTemplate([("system", "{instructions}"), *[(kinds[t["role"]], t["content"].replace("{", "{{").replace("}", "}}")) for t in turns], ("human", "{input}")])
        native = verity([{"role": "system", "content": PROMPTS[prompt]}, *turns, {"role": "user", "content": case["input"]}], case["form"])
        for method in ("json_schema", "function_calling", "json_mode"):
            strict = {} if method == "json_mode" else {"strict": True}
            answers[:] = [(200, fine)]
            try:
                (template | model(max_retries=0).with_structured_output({"title": "reply", **case["form"]}, method=method, **strict)).invoke({"instructions": PROMPTS[prompt], "input": case["input"]})
            except Exception:
                pass  # a stand-in calls no tool
            found.setdefault((arm, method), set()).update(d.split(":")[0] if "schema" in d.split(":")[0] else d for d in differs(native, sent[-1][1]))
for (arm, method), what in found.items():
    print(f"{arm}, {method}:", *(sorted(what) or ["the same as Verity's"]), sep="\n   ")

case = next(c for c in CASES if c["prompt"].startswith("ask"))
print("\nreplies that LangChain hands over with json_schema and strict:")
for r in case["replies"]:
    answers[:] = [(200, r["text"])]
    try:
        value = model(max_retries=0).with_structured_output({"title": "reply", **case["form"]}, method="json_schema", strict=True).invoke("x")
        print(f"   {r['kind']}: {'handed over' if value is not None else 'nothing'}")
    except Exception as e:
        print(f"   {r['kind']}: refused, {type(e).__name__}")
for retries in ({}, {"max_retries": 0}):
    before, answers[:] = len(sent), [(503, "")] * 9
    try:
        model(**retries).invoke("x")
    except Exception as e:
        print(f"\nprovider busy, {retries or 'default settings'}: {len(sent) - before} requests, {type(e).__name__}")
print("headers it adds:", sorted(k for k in sent[-1][0] if k.startswith("x-")))
