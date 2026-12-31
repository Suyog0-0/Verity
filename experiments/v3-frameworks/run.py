"""One orchestration, all invented replies, no model. Prints one line of JSON.

    python run.py plain | langchain | langchain-json | langchain-agent | langchain-agent-once | langgraph | autogen | autogen-team | agent-framework

A stand-in plays the model and gives back the invented reply of cases.json, each time it is asked. Nothing can reach a network: every connection is refused and counted.
"""
import asyncio, json, os, re, resource, socket, sys, time
from pathlib import Path
from typing import Literal, Optional

for name in ("LANGSMITH_TRACING", "LANGCHAIN_TRACING_V2"):
    os.environ[name] = "false"
os.environ["AUTOGEN_DISABLE_RUNTIME_TRACING"] = "true"
network = []


def refused(self, address, *_):
    network.append(str(address))
    raise OSError("this experiment has no network")


socket.socket.connect = socket.socket.connect_ex = refused

HERE = Path(__file__).parent
CASES = json.loads((HERE / "cases.json").read_text())
PROMPTS = {p.stem: p.read_text() for p in (HERE / "../../backend/Verity.Api.Tests/Benchmark").glob("*.md")}
MOST = 6  # the stand-in stops here, so that a loop ends
asked = []  # what each request held


class Enough(Exception):
    pass


def reply(system, user, text):
    asked.append((system, user))
    if len(asked) >= MOST:
        raise Enough
    return text


def once(pairs):
    names = [k for k, _ in pairs]
    if len(names) != len(set(names)):
        raise ValueError("the same field twice")
    return dict(pairs)


def model_of(form):
    """The form as a Pydantic class, which AutoGen and Agent Framework want."""
    from pydantic import ConfigDict, create_model

    def kind(f):
        names, types = f.get("enum"), f["type"] if isinstance(f["type"], list) else [f["type"]]
        base = Literal[tuple(n for n in names if n is not None)] if names else int if "integer" in types else str
        return Optional[base] if "null" in types else base

    return create_model("Reply", __config__=ConfigDict(extra="forbid", strict=True), **{k: (kind(f), ...) for k, f in form["properties"].items()})


# ---------- Each way: (instructions, input, form, text) -> what the framework hands over, or an error ----------
def plain():
    def go(system, user, form, text):
        return model_of(form).model_validate(json.loads(reply(system, user, text), object_pairs_hook=once)).model_dump()
    return go


def chat_model():
    from langchain_core.language_models.chat_models import BaseChatModel
    from langchain_core.messages import AIMessage
    from langchain_core.outputs import ChatGeneration, ChatResult

    class StandIn(BaseChatModel):
        text: str
        tool: str | None = None

        @property
        def _llm_type(self):
            return "stand-in"

        def bind_tools(self, tools, **_):
            return self.model_copy(update={"tool": tools[0].name})

        def _generate(self, messages, stop=None, run_manager=None, **_):
            text = reply(messages[0].content, messages[1].content, self.text)
            if not self.tool:
                return ChatResult(generations=[ChatGeneration(message=AIMessage(text))])
            try:  # a provider that calls a tool has already read the arguments as JSON
                call = {"tool_calls": [{"name": self.tool, "args": json.loads(text), "id": "1"}]}
            except ValueError:
                call = {"content": text}
            return ChatResult(generations=[ChatGeneration(message=AIMessage(**{"content": "", **call}))])

    return StandIn


def langchain(parser="PydanticOutputParser"):
    from langchain_core import output_parsers
    from langchain_core.prompts import ChatPromptTemplate
    model = chat_model()
    template = ChatPromptTemplate([("system", "{instructions}"), ("human", "{input}")])

    def go(system, user, form, text):
        value = (template | model(text=text) | getattr(output_parsers, parser)(pydantic_object=model_of(form))).invoke({"instructions": system, "input": user})
        return value if isinstance(value, dict) else value.model_dump()
    return go


def langchain_json():
    return langchain("JsonOutputParser")


def langchain_agent(again=True):  # True is the default of LangChain
    from langchain.agents import create_agent
    from langchain.agents.structured_output import ToolStrategy
    model = chat_model()

    def go(system, user, form, text):
        agent = create_agent(model(text=text), system_prompt=system, response_format=ToolStrategy(model_of(form), handle_errors=again))
        return agent.invoke({"messages": [("human", user)]})["structured_response"].model_dump()
    return go


def langchain_agent_once():
    return langchain_agent(False)


def langgraph():
    from typing import TypedDict
    from langgraph.graph import END, START, StateGraph

    class State(TypedDict, total=False):
        system: str
        user: str
        text: str
        form: dict
        said: str
        value: dict

    graph = StateGraph(State)
    graph.add_node("ask", lambda s: {"said": reply(s["system"], s["user"], s["text"])})
    graph.add_node("check", lambda s: {"value": model_of(s["form"]).model_validate(json.loads(s["said"], object_pairs_hook=once)).model_dump()})
    graph.add_edge(START, "ask"), graph.add_edge("ask", "check"), graph.add_edge("check", END)
    app = graph.compile()
    return lambda system, user, form, text: app.invoke({"system": system, "user": user, "form": form, "text": text})["value"]


def autogen_client():
    from autogen_core.models import ChatCompletionClient, CreateResult, RequestUsage

    class StandIn(ChatCompletionClient):
        component_type, component_config_schema, component_provider_override = "model", None, None

        def __init__(self, text):
            self.text = text

        async def create(self, messages, **_):
            return CreateResult(finish_reason="stop", content=reply(messages[0].content, messages[1].content, self.text), usage=RequestUsage(1, 1), cached=False)

        def create_stream(self, *_, **__):
            raise NotImplementedError

        async def close(self):
            pass

        def actual_usage(self):
            return RequestUsage(1, 1)

        total_usage = actual_usage

        def count_tokens(self, *_, **__):
            return 1

        def remaining_tokens(self, *_, **__):
            return 9999

        @property
        def model_info(self):
            return {"vision": False, "function_calling": False, "json_output": True, "structured_output": True, "family": "unknown", "multiple_system_messages": False}

        capabilities = model_info

        def _to_config(self):
            raise NotImplementedError

    return StandIn


def autogen():
    from autogen_agentchat.agents import AssistantAgent
    client = autogen_client()

    def go(system, user, form, text):
        agent = AssistantAgent("planner", client(text), system_message=system, output_content_type=model_of(form))
        return asyncio.run(agent.run(task=user)).messages[-1].content.model_dump()
    return go


def autogen_team():
    from autogen_agentchat.agents import AssistantAgent
    from autogen_agentchat.conditions import MaxMessageTermination
    from autogen_agentchat.teams import RoundRobinGroupChat
    client = autogen_client()

    def go(system, user, form, text):
        planner, reviewer = AssistantAgent("planner", client(text), system_message=system), AssistantAgent("reviewer", client(text), system_message="Check the reply against the input and send the right one.")
        ran = asyncio.run(RoundRobinGroupChat([planner, reviewer], termination_condition=MaxMessageTermination(3)).run(task=user))
        return model_of(form).model_validate(json.loads(ran.messages[-1].content, object_pairs_hook=once)).model_dump()
    return go


def agent_framework():
    from agent_framework import Agent, BaseChatClient, ChatResponse, Message

    class StandIn(BaseChatClient):
        def __init__(self, text):
            super().__init__()
            self.text = text

        async def _inner_get_response(self, *, messages, stream, options, **_):
            system = options.get("instructions") or next(m.text for m in messages if m.role == "system")
            text = reply(system, next(m.text for m in messages if m.role == "user"), self.text)
            return ChatResponse(messages=[Message("assistant", [text])], response_format=options.get("response_format"))

    def go(system, user, form, text):
        async def run():
            return (await Agent(StandIn(text), instructions=system).run(user, options={"response_format": model_of(form)})).value
        return asyncio.run(run()).model_dump()
    return go


WAYS = {f.__name__.replace("_", "-"): f for f in (plain, langchain, langchain_json, langchain_agent, langchain_agent_once, langgraph, autogen, autogen_team, agent_framework)}


def main(way):
    began = time.perf_counter()
    go = WAYS[way]()
    loaded = time.perf_counter() - began
    out = {"way": way, "load_ms": round(loaded * 1000), "cases": 0, "same_request": True, "right_accepted": 0, "bad_replies": 0, "bad_handed_over": {}, "requests_for_right": 0, "requests_for_bad": 0, "most_requests": 0}
    spent = 0.0
    errors = {}
    for case in CASES:
        for r in case["replies"]:
            asked.clear()
            t = time.perf_counter()
            try:
                value = go(PROMPTS[case["prompt"]], case["input"], case["form"], r["text"])
            except Exception as e:
                value = None
                errors[r["kind"]] = type(e).__name__
            spent += time.perf_counter() - t
            out["cases"] += 1
            out["same_request"] &= bool(asked) and asked[0] == (PROMPTS[case["prompt"]], case["input"])
            out["most_requests"] = max(out["most_requests"], len(asked))
            if r["fine"]:
                out["right_accepted"] += value == json.loads(r["text"])
                out["requests_for_right"] += len(asked)
            else:
                out["bad_replies"] += 1
                out["requests_for_bad"] += len(asked)
                if value is not None:
                    out["bad_handed_over"][r["kind"]] = out["bad_handed_over"].get(r["kind"], 0) + 1
    out |= {"ms_per_question": round(spent / out["cases"] * 1000, 2), "memory_mb": round(resource.getrusage(resource.RUSAGE_SELF).ru_maxrss / (1 << 20 if sys.platform == "darwin" else 1 << 10)), "connections_tried": len(network), "errors": errors}
    return out


if __name__ == "__main__":
    print(json.dumps(main(sys.argv[1])))
