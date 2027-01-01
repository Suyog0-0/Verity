# Frameworks compared, without a model

**A prototype. Nothing here is part of Verity,** its images or its tests on GitHub. What came out, and what it means, is in the [reassessment](../../docs/v3/architecture-reassessment.md#frameworks).

`cases.json` holds 10 inputs that Verity would send, all from invented benchmark cases that are not the unseen ones. Each has one right reply and seven bad ones. They were written by hand, not by a model. The test [`The_frameworks_get_the_same_cases_as_the_native_way`](../../backend/Verity.Api.Tests/Benchmark/CandidateTests.cs) works out the file, says what Verity itself decides about each reply, and fails if the file here is out of date. It then names the right one to copy.

`run.py` gives the same cases to each framework. A stand-in plays the model, and every network connection is refused and counted.

Each framework gets its own environment, because they aren't meant to live together:

```bash
cd experiments/v3-frameworks
uv venv --python 3.12 /tmp/fw-langchain && uv pip install --python /tmp/fw-langchain/bin/python langchain==1.7.1 langchain-core==1.9.8
/tmp/fw-langchain/bin/python run.py langchain
```

| Way | Install |
|---|---|
| `plain`, `langchain`, `langchain-json`, `langchain-agent`, `langchain-agent-once` | `langchain==1.7.1 langchain-core==1.9.8` |
| `langgraph` | `langgraph==1.3.6` |
| `autogen`, `autogen-team` | `autogen-agentchat==0.7.5 autogen-core==0.7.5`. **Archived in November 2026. Never use it in the product** |
| `agent-framework` | `agent-framework-core==1.29.0` |

Nothing needs a key or an account.

## The LangChain arm

| File | What it is |
|---|---|
| `candidate-2.json` | **An arm of the [plan before the next evaluation](../../docs/v3/next-evaluation.md#the-plans-before), never sent.** The new prompts letter by letter, with their examples once more as turns of a conversation. No model has seen it |
| `candidate.py` | Makes and checks it with LangChain's few-shot template. It needs nothing but the worker's own Python |
| `request.py` | Shows what LangChain's own provider class would send and what it hands over. [What came out](../../docs/v3/architecture-reassessment.md#langchain-once-more) |
| `candidate.json` | The first candidate, for the [comparison](../../docs/v3/prompt-comparison.md) of 31 December 2026. It was never sent, and stays as it was |

```bash
uv venv --python 3.12 /tmp/fw-request && uv pip install --python /tmp/fw-request/bin/python langchain-core==1.9.8 langchain-openai==1.8.11
/tmp/fw-request/bin/python request.py
```
