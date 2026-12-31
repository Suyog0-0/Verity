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

`candidate.py` makes `candidate.json`: the one framework candidate that could become a third arm of the [comparison of the prompts](../../docs/v3/prompt-comparison.md). It was frozen before any reply. **It wasn't sent:** the new prompts [did better](../../docs/v3/prompt-comparison.md#what-follows) than the old ones, and it was only meant for the case that they don't. It needs nothing but the worker's own Python.
