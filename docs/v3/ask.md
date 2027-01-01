# Ask: how a question is read

Ask reads a question with fixed rules, without an AI model. This page covers the work of 1 January 2027: everyday wording, typing mistakes and follow-ups. It is on `v3-dev` and **not live**. How a question with several queries is planned is in [architecture](architecture.md#ask-agent).

## What happens to a question

1. **Is it a follow-up?** "And by gender?" changes one part of the query before it: the number, the groups or a limit. The rest stays. Without a question before it, this step is skipped.
2. **The fixed rules read it.** Everyday words and words of insurers are first turned into Verity's own, such as "did we turn down" into "were rejected".
3. **If they stop, Verity searches for a meaning.** With exactly one, it runs without a model.
4. **Otherwise it asks or explains.** Several meanings become choices. With none, Verity says what stopped it.

The answer always says how the question was read.

| Case | What Verity does |
|---|---|
| A slip, such as "avrage premuim" | Shows the corrected question to choose. It never corrects silently, because a slip can be a name |
| "And by gender?" after "claims by region" | Asks whether that replaces the region or comes on top |
| A follow-up that also works as a new question | Offers it as a new question |
| A follow-up that fits nothing, such as "and next year?" | Says so, and asks for the whole question |
| "List the customers in the North" | Explains that it answers about groups |

**What the page sends for a follow-up** is Verity's own wording of the last query, not what the person typed. It is checked like any question, isn't stored, and never goes to a model. The page forgets it when you leave.

## How well it works

79 new questions were written and committed before their only run. 56 have an answer. 23 don't, or answering would be a guess. The old rules got the same questions.

| | Old rules | **New rules, only run** | After the causes were fixed |
|---|---|---|---|
| Answered as written down | 22 | **30** | 34 |
| Answered with the same numbers or more, in another form | 6 | **6** | 7 |
| The right one offered as a choice | 7 | **11** | 11 |
| No answer, although there is one | 18 | **9** | 4 |
| Answered wrongly | 3 | **0** | 0 |
| Answered, although there is no answer | 2 of 23 | **1 of 23** | 0 of 23 |
| Of all answers, the right ones (precision) | 28 of 33, 85% | **36 of 37, 97%** | 41 of 41 |
| Of the 56, answered right at once (recall) | 28, 50% | **36, 64%** | 41, 73% |
| The same, with the right choice offered | 35, 63% | **47, 84%** | 52, 93% |

- **The middle column is the one that counts.** The last one shows repairs, and the set is used up.
- **The second row was judged by hand** after the run. For example, "Were there more claims in 2024 than in 2023?" shows both numbers, and the set expected the change. Counted strictly, 30 of 37 answers are as written down.
- **The one false answer** was "List the customers in the North", which got a count. It is refused now.
- **The old rules' wrong answers** were follow-ups read as new questions: "only the pending ones" lost the regions.
- **10 of the 11 choices are slips.** They cost one more click on purpose.
- **This is no independent proof.** The same author wrote rules, questions and answers.

The sets are [`ask-wording.json`](../../backend/Verity.Api.Tests/Benchmark/ask-wording.json) (85 questions to work with) and [`ask-wording-fresh.json`](../../backend/Verity.Api.Tests/Benchmark/ask-wording-fresh.json) (SHA-256 `8fdb60b325075942aa13639245fa6cb9566986c9a7ebb2a772fadfd55ac84425`). [`WordingTests`](../../backend/Verity.Api.Tests/Benchmark/WordingTests.cs) runs both. It also checks that a follow-up never changes more than one part.

## A fault that was found

"How did the average premium change from 2022 to 2024?" ended in an internal error, because one of its possible dates has no day to count by. It is fixed here. **The rules that are live have the same fault.** Nobody gets a wrong number from it, only an error.

## Does Ask need a model?

**No, as far as these tests show.** With its new prompt GLM got [8 of 12 questions right](prompt-comparison.md#what-happened), and Verity's own search gets those 12 and [20 more](next-evaluation.md#why-ask-gets-no-request) without it. A smaller job for GLM was looked for and not found:

- **Unknown words** would be the useful one, but a word that Verity doesn't know may be a name. It must not leave.
- **Choosing between several meanings** is a guess for a model. The person knows which one they mean.
- **Explaining an answer** would need the results, which no model may see.

## What it can't do

- A slip together with a year, such as "Did claims increse between 2023 and 2024?", gets a message about the year.
- "Over 2000 … in 2024" in one sentence stops, unless the amount is named: "with claim amount over 2000".
- A follow-up changes one part. "And by gender for 2024?" has to be written out.
- A follow-up can go on from one query, not from an answer that needed several.
- No question from a real user was tried.
