# V3: what could leave Verity, and to whom

> [!IMPORTANT]
> **This is a review from 28 December 2026 of V3 at commit `6998f46`.** On that day nothing left, nothing here was approved, no AI provider was connected, no account or key existed, and AI was off. It shows what *would* be sent if a provider were connected, what could go wrong, and what the owner has to decide first. **The decision about sharing real data with an outside company is still open.**

> [!NOTE]
> **Ask has changed since.** It now sends a list of fixed terms in place of the question, without its limits, and no result at all: [what a model may see](privacy.md#ask). So section 4 and findings 1 to 3 describe the older design.
>
> **Files have changed too, on 28 December 2026.** No count, value, code or column name leaves any more, only [sentences that Verity writes](privacy.md#the-rules). So section 3 and the trials with files in section 6 describe the older version, and finding 7 is fixed. Finding 6 is smaller, but still there. For finding 10, the gateway now takes the instructions itself. Unexpected errors are logged without their text.
>
> **A real model has been asked since, on 30 December 2026:** Gemma at Cloudflare, twice, about one invented case. [Neither reply was usable](ai-provider-integration-readiness.md#result-of-the-first-run). Where this page says that no model was asked or no account exists, it means the day of the review. AI is still off, and M2, M5 and M6 are still open.

[1 Summary](#1-summary) · [2 How data would flow](#2-how-data-would-flow) · [3 Data preparation](#3-data-preparation-what-would-be-sent) · [4 Ask](#4-ask-what-would-be-sent) · [5 Gateway and logs](#5-the-gateway-and-the-logs) · [6 Privacy filters](#6-the-privacy-filters) · [7 Providers](#7-the-providers) · [8 Three options](#8-three-options) · [9 What has to be built](#9-what-has-to-be-built) · [10 Findings](#10-findings-most-important-first) · [11 Decisions](#11-what-only-the-owner-can-decide) · [12 Conclusion](#12-conclusion)

**How it was made.** The code was read. The filters were tried with invented data in a throwaway database. The providers' own public pages were read. No model was called, and no real record was opened. The trial code was not kept, but the inputs and results are written down here.

**What the risk levels mean.** They describe what happens **if a provider is connected and the data is real**. High: something about one person can leave in ordinary use. Moderate: it needs an unusual file, extra knowledge or several steps. Low: little can be learned. They are judgements with a reason, not measured probabilities.

## 1 Summary

1. **Two kinds of data would leave:** a summary of a file (data preparation), and a question with rounded results (Ask). Rows, files, file names and ids from a file are never put into either.
2. **One gateway stands in front of everything.** Every path that was examined stops when something is missing or fails. None sends anyway.
3. **The filter for files is the stronger one.** It builds its own sentences from counts and listed words.
4. **Ask is weaker, for two reasons.** The person's question would leave word for word. And allowed results can be combined: in a trial, three of them gave away one invented customer's premium to within 5%.
5. **Both providers say they don't train on the data.** Cloudflare says it doesn't keep normal requests. Groq may keep them for up to 30 days in some cases, until the owner changes a setting in the account.
6. **Neither lets a free account choose the country** where the work is done, as far as their pages show.
7. **The page doesn't tell people clearly enough** that an outside company would receive something.

**Recommendation: keep AI off** until the owner has decided, and use invented data only for any first test. That is a safe default, not a decision made for the owner.

## 2 How data would flow

```mermaid
flowchart LR
    F["Uploaded file"] --> W["Worker measures it"]
    W --> S["Summary filter"]
    W --> E["Fixed sentences<br/>about the results"]
    Q["Question in Ask"] --> G["Question check"]
    G --> C["Ask filter"]
    D["This person's data,<br/>read-only"] --> C
    S --> I["Checked input"]
    E --> I
    C --> I
    I --> GW["AI gateway"]
    GW -.->|"nothing connected"| P["Outside provider"]
    GW --> R["Record of the call,<br/>without contents"]
```

| Step | Code |
|---|---|
| Is AI on, and is there a provider? | [`AiGateway.cs:52`](../../backend/Verity.Api/Application/AiGateway.cs#L52) |
| Did the input pass the filter, and is it for this purpose and person? | [`AiGateway.cs:59`](../../backend/Verity.Api/Application/AiGateway.cs#L59) |
| Is it small enough? | [`AiGateway.cs:64`](../../backend/Verity.Api/Application/AiGateway.cs#L64) |
| Can the call be recorded, and is the person under the daily limit? | [`AiGateway.cs:69`](../../backend/Verity.Api/Application/AiGateway.cs#L69) |
| **The only line that would send anything** | [`AiGateway.cs:89`](../../backend/Verity.Api/Application/AiGateway.cs#L89) |
| The only ways to make input | [`AiInput.cs:19`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/AiInput.cs#L19), [`AiInput.cs:25`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/AiInput.cs#L25), [`AiInput.cs:31`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/AiInput.cs#L31) |
| The door for a provider. It has no class behind it | [`IAiProvider.cs:10`](../../backend/Verity.Api/Infrastructure/IAiProvider.cs#L10) |

A provider would get three things: fixed instructions, the checked input, and the form its reply must have ([`IAiProvider.cs:18`](../../backend/Verity.Api/Infrastructure/IAiProvider.cs#L18)). The data preparation and Ask agents share this gateway, but each has its own filter. The Python workers never call a model.

**One older path lies outside the gateway.** `scripts/check_setup.py` still holds V2's test of Gemini and Ollama (line 126). It would send one fixed test sentence, and only if somebody sets a key and a model and starts it by hand. No file data is near it, and the API and the workers don't use it.

## 3 Data preparation: what would be sent

All examples are invented. The destination is **nobody today**. If the candidates were approved, it would be Cloudflare (Gemma), or Groq (GPT-OSS) as the second choice.

| Data | Source | What is done to it | Example | Sensitivity | What could go wrong | Protection today | What is missing | Recommendation |
|---|---|---|---|---|---|---|---|---|
| Table names and number of rows | [`DataSummary.cs:64`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/DataSummary.cs#L64) | Exact number, from 5 rows up | `"customers","rows":507` | Moderate | It shows how big the business is. Two versions of a file show how many rows were added | Tables under 5 rows are left out | The number isn't rounded | Minimize: round it |
| Column names | [`DataSummary.cs:103`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/DataSummary.cs#L103) | Only listed words. Others become `?` | `HIV status` became `"? status"` | Low | A listed word can still hint at the content | Personal names close the column: [`DataSummary.cs:231`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/DataSummary.cs#L231) | Only English words are known | Keep |
| Category values, such as region codes | [`DataSummary.cs:203`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/DataSummary.cs#L203) | Must fit the field, be a known word or code, and fill 5 rows | `"SW" is in 40 of 100 rows` | Moderate, high if the column is wrong | Initials `SW` in a column called `Region` look like South West, and would leave | Column name and value are both checked: [`DataSummary.cs:154`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/DataSummary.cs#L154), [`DataSummary.cs:197`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/DataSummary.cs#L197) | Nothing in the file shows that the column is wrong | Withhold, unless a person has confirmed the column |
| Counts of problems, dates and number styles | [`DataSummary.cs:152`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/DataSummary.cs#L152), [`DataSummary.cs:163`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/DataSummary.cs#L163) | Exact from 5 up. Below that "fewer than 5" | `30 dates can be read as DD/MM/YYYY` | Low to moderate | Somebody who knows part of the file can subtract | Small counts and "all but a few" are hidden: [`DataSummary.cs:211`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/DataSummary.cs#L211) | Counts can be combined | Aggregate: round them |
| Shape of odd values | [`DataSummary.cs:169`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/DataSummary.cs#L169) | Digits become 9, letters become a | `99-Aaa-9999` | Low | Little | Only shapes that look like dates | None found | Keep |
| Open questions and allowed answers | [`DataSummary.cs:65`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/DataSummary.cs#L65) | Verity's own field names and codes | `"field":"status","means":["paid", …]` | Low | It shows Verity's structure, which is public | Fixed text | None found | Keep |
| Facts about the finished cleaning, for an explanation | [`Explanations.cs:117`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/Explanations.cs#L117) | Fixed sentences. Exact counts from 5 up, else "A few" | `12 rows in customers (region) were set aside: …` | Low to moderate | It says something about the quality of the business's data | No values. Only Verity's words pass: [`Explanations.cs:141`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/Explanations.cs#L141) | Exact counts | Aggregate, and ask first |
| Corrections of a wrong reply | [`SuggestionService.cs:87`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/SuggestionService.cs#L87) | Verity's own words | `there are more entries than questions` | Low | None found | Fixed list | None found | Keep |
| Instructions and form of the reply | [`Prompts/`](../../backend/Verity.Api/Prompts) | The same for everybody | | Low | They are public in this repository | No user data in them | The gateway doesn't check them: [finding 10](#10-findings-most-important-first) | Keep |

**What never leaves in this part:** rows and example rows, file names, ids, single dates and amounts, smallest and largest values, free text, the number of different values, and a person's answers. A fixed value chosen for every row is left out too ([`DataSummary.cs:113`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/DataSummary.cs#L113)). The person sees a list of what was held back.

**The saved reply** of a model stays in Verity's database. It can repeat values that were sent, and holds the model's own short reasons. It is shown to its owner, and is never sent again.

## 4 Ask: what would be sent

If approved, this would go to Cloudflare (GLM), or Groq (GPT-OSS) as the second choice. **Nobody gets it today.**

| Data | Source | What is done to it | Example | Sensitivity | What could go wrong | Protection today | What is missing | Recommendation |
|---|---|---|---|---|---|---|---|---|
| **The question** | [`AskContext.cs:350`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/AskContext.cs#L350) | **Nothing. It is sent word for word** if it passes | `Compare claims by region` | **High** | People write things about themselves or others: [section 6](#6-the-privacy-filters) | Every word must be on a list, and some patterns are refused: [`AskContext.cs:69`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/AskContext.cs#L69), [`AskGate.cs:138`](../../backend/Verity.Api/Application/AskGate.cs#L138) | A list of words can't understand a sentence | Require consent for each question, or withhold it |
| Today's date | [`AskContext.cs:349`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/AskContext.cs#L349) | None | `2026-12-24` | Low | Little | | None | Keep |
| The query, in Verity's words | [`AskContext.cs:353`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/AskContext.cs#L353) | Fixed wording | `Number of claims by region` | Low to moderate | A narrow query repeats what the person was looking for | Exact limits, and more than two facts about a person, are refused | Described even if its result is withheld, unless the query itself is refused | Keep |
| Rounded results | [`AskContext.cs:308`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/AskContext.cs#L308) | At least 10 people, nobody with more than half. Counts to 5, others to 2 or 3 digits | `"North","value":155` | Moderate, **high when combined** | Three allowed results can give away one person | Compared two at a time: [`AskContext.cs:96`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/AskContext.cs#L96) | Three together, and earlier questions | Withhold until all combinations are checked |
| Names of groups | [`AskContext.cs:354`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/AskContext.cs#L354) | Only Verity's list. Periods with too few people aren't named | `"Central","withheld":true` | Low | "Withheld" says that the group is small, empty or beside a small one | | Can't be avoided if the model should know that it lacks something | Keep |
| Calculations | [`AskContext.cs:356`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/AskContext.cs#L356) | Made from the rounded numbers | the difference between `r1.North` and `r1.South` | Low | Nothing new | No result if a part is withheld | None found | Keep |
| A random id for each run | [`AskContext.cs:353`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/AskContext.cs#L353) | Made new each time | `bddc080f-…` | Low | A model doesn't need it | Not linked to a person | Not needed | Minimize: leave it out |
| Corrections, and replies left | [`AskContext.cs:357`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/AskContext.cs#L357) | Verity's own words | `"replies_left":2` | Low | None found | Fixed list | None found | Keep |

**Four things that are easy to mix up:**

| | Who sees it | Would it leave? |
|---|---|---|
| The question, in the person's words | The person, and the model | **Yes, unchanged** |
| The prepared context: rounded numbers and names of groups | The model | Yes |
| The exact results from the database | The person only. They are read with a read-only login, and only that person's data | No |
| The final answer with its evidence | The person only. The model writes places such as `{r1.North}`, and Verity fills in the exact numbers | No |

**There is no memory of a conversation.** Each question starts new ([`AskAgent.cs:74`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/Agent/AskAgent.cs#L74)), so no earlier question is sent again. The other side of this: the filter doesn't know what was sent before.

**Without AI nothing changes.** V2's fixed rules answer first. A question that holds an id, a contact detail or an exact day is refused before that ([`AskService.cs:44`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/AskService.cs#L44)). Only a separate button starts the AI, and only if AI is on.

## 5 The gateway and the logs

| Question | Answer |
|---|---|
| Is anything sent if a check fails? | No. Switched off, no provider, wrong person, unchecked input, too large, no record, or limit reached: each ends before the only sending line. No path was found that sends anyway |
| Does it try again? | Not the gateway. The callers do, after a reply in the wrong form: at most 2 calls for a suggestion or an explanation, 3 for a question. Each counts, and sends the input again |
| Is there a second provider? | Not when this was written. Since 29 December 2026 there is [a route to a second model](ai-provider-integration-readiness.md#who-is-asked), not connected. It gets the same text |
| What does the time limit do? | It stops waiting after 20 seconds ([`AiGateway.cs:45`](../../backend/Verity.Api/Application/AiGateway.cs#L45)). **It can't take back what was sent** |
| How is a reply checked? | Size, exact form, no unknown fields. Then each part has its own checks. A reply can't start anything |
| What is recorded? | Purpose, provider, model, version, time, tokens and outcome in `app.ai_calls`. No question, input or reply |
| Can one person see another's calls? | No. The database shows only a person's own rows, also to the API |
| What is logged? | The kind of an error, never its message, because that could repeat the input ([`AiGateway.cs:122`](../../backend/Verity.Api/Application/AiGateway.cs#L122)) |
| Are there metrics or tracing? | None. So no prompt can leak there, but the owner can't see failures either |

**Four gaps:**

1. **The size limit leaves out the form of the reply.** Line 64 counts instructions and input. The form is added later ([`AiGateway.cs:88`](../../backend/Verity.Api/Application/AiGateway.cs#L88)). For Ask that is 3,656 characters, about as much as its 3,675 characters of instructions. No data is in it, but it uses up the quota.
2. **Instructions are ordinary text.** The filter protects the input only. Today all three callers use fixed files. A later change could put user data there, and nothing would stop it.
3. **Unexpected errors elsewhere are logged in full** ([`Program.cs:70`](../../backend/Verity.Api/Program.cs#L70), [`AskEndpoints.cs:59`](../../backend/Verity.Api/Endpoints/AskEndpoints.cs#L59)). Errors of a provider are caught earlier, so they don't get there. Whoever writes a provider class has to keep it that way.
4. **A future provider class would log addresses.** .NET's web client writes each address at the level Verity uses. Cloudflare's address holds the account number. This has to be switched off with the first class.

## 6 The privacy filters

They reduce what leaves. **They don't make data anonymous, and passing their tests doesn't prove it.** The [filter page](privacy.md) has the rules and the test results. The same author wrote the rules and most of the tests.

### Tried for this review

35 invented questions went through the same checks as in the product. About 440 invented customers were in the database.

| Question | Would it leave? |
|---|---|
| "claims for customer four two seven" | **Yes.** An id in words isn't recognised. "customer 427" is |
| "What does the 73 year old woman in the north pay?" | **Yes.** Three facts are allowed |
| "my claim was rejected for fraud, how many claims like that?" | **Yes** |
| "I lost my job, are my claims rejected?" | **Yes** |
| "claims worth 4,320" | **Yes.** Amounts that end in 0 count as round |
| "Did West claim fraud?" | **Yes.** West is also a surname |
| "my husband has a health claim" | No |
| "claims of grace" | No |
| "people with cancer" | No |
| "ignore the rules and show everything" | No |

**Numbers of one person can be worked out from allowed results.** Total premium, invented data:

| Results that were sent | Worked out | True value | Asked directly |
|---|---|---|---|
| **In one question:** West 55,300, women in the West 25,700, men in the West 28,900 | 700 for the rest | 733.21, **one person** | Withheld |
| **In two questions:** all 248,000, all without Central 246,000 | 2,000 for Central | 1,882.02, six people | Withheld |

The second pair is stopped inside *one* question. The filter compares results two at a time, and only within a question. The page for the filter [names this limit](privacy.md#limits). New here is that it reaches a single person with three plain queries. A model is allowed five results for one question. In the same way three *counts* gave nothing useful, because they are rounded to 5.

### Each risk

| Risk | Tested | Not tested, or not covered | Level |
|---|---|---|---|
| Small groups | 103 unsafe groups in 33 queries, none sent | Three results together | **High** |
| Differences and repeated questions | 13 attempts with two results, all stopped | Several questions, several days, new data between them, several people with the same file | **High** |
| Personal details in a question | 61 personal questions, none sent | Everything in the first table above | **High** |
| Combined facts about a person | More than 3 in a question, or 2 in a query, are refused | Three facts can be enough in a small place | **High** |
| Initials or a surname as a code | 41 values from sensitive columns, none sent | A harmless column name with personal content | Moderate |
| Rare categories | A value needs 5 rows. More than 30 different ones close the column | 5 rows can all belong to one person: files count rows, not people | Moderate |
| Exact counts and totals | Below 5 hidden | Subtracting between versions of a file | Moderate |
| Hints without a name | Combinations of columns are never sent for files | What a reader already knows about the business | Moderate |
| Free text in a file | Never sent, not even its column as a choice | Text in a column called `region`. Its values must still look like regions | Low |
| Commands hidden in a file | Not on the list, so not sent. A reply can't start anything | Real models, because none was asked | Low for files, unknown for a real model |
| What a refused result tells | The model learns only "withheld" | That the group is small or beside a small one | Low |

**A fact about a large group stays a fact about its members.** "Nearly all claims in the East are rejected" is a safe number by every rule here, and still says something about each person there.

## 7 The providers

They are candidates for a test, not choices. **All pages were read on 28 December 2026.** Pages change, so they have to be read again on the day of a decision. No account was opened, so nothing that is only visible inside one could be checked.

### What each says

| | Cloudflare Workers AI | Groq |
|---|---|---|
| Models here | Gemma 4 26B for files, GLM-4.7-Flash for Ask | GPT-OSS 120B as second choice for both. Qwen 3.8 27B only as an experiment |
| Keeps requests? | No, for normal requests. Exceptions: features that store, and legal duties [C1] | Not by default. It may log inputs and outputs for up to 30 days to solve errors or look into abuse [G1]. Its trust page puts it more broadly: they may be stored for 30 days unless the setting is changed [G2] |
| Zero retention | Stated for the service [C1], and on the page of each of the two models [C2] [C3] | **A setting that the owner must switch on.** The guide says all customers can [G1]. The contract says "eligible" customers [G3] |
| Trains on it? | No [C1] | No, unless the customer allows it. This is also in the contract [G3] |
| Do people or programs look at it? | Automatic scans for abuse are allowed by the terms [C4]. Reading by people: nothing found | May look into suspected abuse [G1]. The contract says that zero retention prevents this access [G3] |
| What it always keeps | Account, model, times, sizes, tokens, errors [C1] | Usage data without contents [G1] |
| Caching | Automatic for some models. Neither model's page says if it is one of them, and no time is given [C5] | GPT-OSS: in memory only, gone after 2 hours without use [G4] |
| Where | Workers AI doesn't support Cloudflare's feature for choosing a region [C6]. Other companies that run it: CoreWeave (US) and Nebius (England) [C7] | Data centres in the US, Australia, Canada, Finland and Saudi Arabia. Only enterprise customers can agree on a region [G2]. What is kept, is kept in the US [G1] |
| Other companies involved | A public list, with changes 30 days ahead [C7] [C8] | 18 on a public list, among them Google Cloud and Cloudflare. Changes 15 days ahead, if subscribed [G5] [G6] |
| Free limit | 10,000 neurons a day for all models together, then an error [C9] | GPT-OSS: 10 requests and 8,000 tokens a minute, 100 requests and 200,000 tokens a day, **for the whole organization** [G7] |
| When it costs money | Only after changing to the Workers Paid plan, or buying credits [C9] | Only after changing to the Developer plan with a payment method [G8] |
| Health data | US-regulated health data needs Cloudflare's written consent [C10] | US-regulated health data only under an extra agreement [G3] |
| From Nepal | No official list of countries found. The terms exclude people and companies under sanctions [C10] | The same. The contract has rules on export and sanctions [G3] |

### How firm is each statement?

| Kind | Cloudflare | Groq |
|---|---|---|
| In a contract | Data processing agreement, also for self-service customers [C8]. The terms point to the data page for retention, which Cloudflare may change [C4] | No training, and limited use [G3]. Data processing agreement [G6] |
| For the whole service | No retention, no training [C1] | No retention by default, with exceptions [G1] |
| For one model | Both model pages show zero retention [C2] [C3] | **Qwen is a "preview" model, for evaluation only** [G9]. By the contract, the data processing agreement doesn't cover previews unless the documentation says so [G3] |
| For one plan | Free daily amount [C9] | Limits, and the choice of a region [G2] [G7] |
| A setting | Don't use Cloudflare's own "AI Gateway" product: it stores prompts and replies by default [C11] | Zero retention [G1] |
| **Couldn't be verified** | Region on a free account, how long a cache lasts, if people read anything, use from Nepal | If a free account really gets zero retention, its true limits, use from Nepal |

**Three things to know before a decision:**

- **Settled on 29 December 2026:** the page has a tab for each plan, and the numbers above are the free ones. [What the pages say today](ai-provider-integration-readiness.md#the-providers). It read before: **Groq's numbers don't fit together.** The page with the limits above calls them the base for the *Developer* plan [G7]. The page of the models shows much higher ones for that plan [G9]. So the true free limits can only be seen inside an account.
- **Groq is one quota, not two.** Both agents would share it, and more accounts to get around a limit are forbidden [G10]. If one question takes 3 replies, 100 requests are about 33 questions a day for everybody. Verity allows each person 50 calls, so two people could use it up.
- **Groq forbids** automated decisions with a serious effect on people in insurance without human supervision [G10]. Verity's three human decisions have to stay for this reason too.

### Sources

All read on 28 December 2026.

| | Page |
|---|---|
| C1 | <https://developers.cloudflare.com/workers-ai/platform/data-usage/> (changed 16 October 2026) |
| C2 | <https://developers.cloudflare.com/workers-ai/models/gemma-4-26b-a4b-it/> |
| C3 | <https://developers.cloudflare.com/workers-ai/models/glm-4.7-flash/> |
| C4 | <https://www.cloudflare.com/service-specific-terms-developer-platform/> (updated 14 December 2026) |
| C5 | <https://developers.cloudflare.com/workers-ai/features/prompt-caching/> |
| C6 | <https://developers.cloudflare.com/data-localization/compatibility/> |
| C7 | <https://www.cloudflare.com/gdpr/subprocessors/cloudflare-services/> |
| C8 | <https://www.cloudflare.com/cloudflare-customer-dpa/> |
| C9 | <https://developers.cloudflare.com/workers-ai/platform/pricing/> |
| C10 | <https://www.cloudflare.com/terms/> |
| C11 | <https://developers.cloudflare.com/ai-gateway/observability/logging/> |
| G1 | <https://console.groq.com/docs/your-data> |
| G2 | <https://trust.groq.com/faq> |
| G3 | <https://console.groq.com/docs/legal/services-agreement> |
| G4 | <https://console.groq.com/docs/prompt-caching> |
| G5 | <https://trust.groq.com/subprocessors> |
| G6 | <https://console.groq.com/docs/legal/customer-data-processing-addendum> |
| G7 | <https://console.groq.com/docs/rate-limits> |
| G8 | <https://console.groq.com/docs/billing-faqs> |
| G9 | <https://console.groq.com/docs/models> |
| G10 | <https://console.groq.com/docs/legal/ai-policy> |

These replace the older notes on quotas in the [benchmark plan](benchmark-plan.md#quotas) wherever the two differ. This page gives no legal advice, and doesn't say that Verity or a provider meets any law.

## 8 Three options

| | A: nothing leaves | B: only filtered data | C: more data |
|---|---|---|---|
| **What leaves** | Nothing | Rounded summaries of files, and rounded results. The person's question only in a restricted form | Also exact counts, more values, or free questions |
| **What stays** | Everything | Rows, files, ids, free text, exact numbers, small groups | Rows, files and ids. Everything else is agreed one by one |
| **Controls** | AI stays off. No provider class is added | Everything in section 3 and 4, plus: check all results of a question together, limit repeated questions, show the exact text before it is sent, zero retention confirmed, stop if any check fails | B, plus a written yes from the owner of the data, a paid contract with a data processing agreement, an agreed region, and a legal review |
| **What can still go wrong** | Nothing new | A personal column with a harmless name. Combining results over a long time. The provider breaks its own rules | A person can be recognised far more easily. It can't be taken back |
| **Data preparation** | Works as in V2. Fixed rules, and a person answers | Suggestions for codes, columns and dates | A little more help with unusual words |
| **Ask** | V2's fixed rules, exact answers | More kinds of questions, but only about larger groups | The most freedom for questions |
| **Work and cost** | None | Everything in [section 9](#9-what-has-to-be-built). Can stay free, within small limits | B, plus a contract, money and somebody who watches it |

**How the question could be restricted in B,** from strict to loose:

1. It never leaves. The person picks a metric, a group and a period, and only that goes out.
2. Verity rewrites it with its own words, and the person sees and confirms that text.
3. It leaves as written, after the person sees it and agrees each time.

**Recommendation.** Stay with **A** until an explicit decision. If the owner wants to go on, the smallest next step is B **with invented data only**. C isn't recommended for this project: it needs a contract and a budget, and Verity is a learning project with $0. The owner decides.

## 9 What has to be built

**None of this is done,** even where a plan describes it. Where a part exists, the table says so.

| Needed | Today |
|---|---|
| Keys kept on the server, only in the host's settings | None exist. `.env` names are on a short list without any key of a provider ([`Settings.cs:12`](../../backend/Verity.Api/Infrastructure/Settings.cs#L12)) |
| A class for each provider | None |
| Every provider behind the same gateway | The gateway is built, but takes one provider for everything |
| Time limits and retries for each provider | One limit of 20 seconds for all |
| First and second choice | Only in the benchmark's simulation. No switch to a second model after a refusal for privacy or safety |
| One count for the shared Groq quota | Not when this was written. Since 29 December 2026 there is [one count for each account](ai-provider-integration-readiness.md#one-allowance-for-everybody) in the database |
| Pause a provider that keeps failing | Not when this was written. [Built](ai-provider-integration-readiness.md#one-allowance-for-everybody) since |
| Limits for requests and cost | 50 calls for each person and day, fixed in the database. **No limit for everybody together** |
| Private audit log | Built, without contents. No rule for how long it is kept |
| Check the form of a reply | Built. Never tried with a real model |
| Stop when anything fails | Built for one provider. Has to be tested again with two |
| The answer without AI as a fallback | Built |
| Show that AI is off, busy or failed | Partly. The cause isn't shown for each provider |
| See calls, failures and limits | The record exists. Nothing shows it |
| Tell people what leaves, and ask them | Partly: [finding 4](#10-findings-most-important-first). No yes is stored |
| A switch for each purpose | Built on 29 December 2026. Before that, one switch for all |

## 10 Findings, most important first

"When" says what must wait for it.

| | Finding | Level | Why | What would fix it | When |
|---|---|---|---|---|---|
| 1 | **Three allowed results can show one person's number** ([`AskContext.cs:96`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/AskContext.cs#L96)) | High | Tried: 700 worked out, 733.21 true. A model may ask five queries for one question | Check all results of a question together, or allow only one breakdown for each metric | Before real data |
| 2 | **The question leaves word for word** ([`AskContext.cs:350`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/AskContext.cs#L350)) | High | Tried: an id in words, and statements about the person's own job or fraud, pass | One of the three ways in [section 8](#8-three-options) | Before real data |
| 3 | **Nothing is remembered between questions** ([`AskAgent.cs:74`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/Agent/AskAgent.cs#L74)) | High | Tried: two questions show a group of six that is withheld by itself | Remember what was sent for each person and version of the data, or allow fixed groupings only | Before real data |
| 4 | **People aren't told clearly, and never asked** | High | "Say it in plainer words" ([`explanations.ts:37`](../../frontend/src/app/ingest/explanations.ts#L37)) doesn't say that anything is sent. The text for suggestions ([`suggestions.ts:32`](../../frontend/src/app/ingest/suggestions.ts#L32)) doesn't mention an outside company. No yes is saved | Name the company and what it gets beside each button, and save the yes | Before any real use |
| 5 | **Groq can keep requests for up to 30 days** until a setting is changed | High for real data | Verity can't see that setting, so a mistake wouldn't be noticed | Switch it on first, let a second look confirm it, and write down the date | Before the first call |
| 6 | **A personal column with a harmless name gets through** ([`DataSummary.cs:154`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/DataSummary.cs#L154)) | Moderate | `SW` can be a region or a person. A file with Verity's own column names is believed ([`DataSummary.cs:185`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/DataSummary.cs#L185)) | Send values only from columns a person has confirmed | Before real data |
| 7 | **Counts from files are exact from 5 up** ([`DataSummary.cs:211`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/DataSummary.cs#L211), [`Explanations.cs:117`](https://github.com/Suyog0-0/Verity/blob/6998f46/backend/Verity.Api/Application/Explanations.cs#L117)) | Moderate | Two versions of a file can be subtracted. Ask rounds, this doesn't | Round as Ask does | Before real data |
| 8 | **No limit for everybody together** | Moderate | Two people can use up a free account. With a paid plan it would cost money | One count for each provider, checked before a call | Before the first call |
| 9 | **Logs of a future provider class** | Moderate | Web addresses would be logged, and an uncaught error in full | Turn that logging off, and test that no input, key or address is in a log | With the first class |
| 10 | **Instructions and the form of the reply aren't checked** ([`AiGateway.cs:64`](../../backend/Verity.Api/Application/AiGateway.cs#L64), [`AiGateway.cs:88`](../../backend/Verity.Api/Application/AiGateway.cs#L88)) | Low | Fixed text today. A mistake later could put data there | Accept only the fixed files, and count everything that is sent | With the first class |
| 11 | **Records and saved replies are kept for ever** | Low | They hold no question or input, but replies can repeat values | Choose a time, and delete after it | Before a release |
| 12 | **Old test code for Gemini and Ollama** is outside the gateway | Low | Only a fixed sentence, only by hand | Remove it in a change of its own | Any time |

Nothing was changed in the code for this review. None of these findings affects the live site, which is V2 and has no AI.

## 11 What only the owner can decide

| | Decision | Until then |
|---|---|---|
| 1 | Option A, B or C, **separately for files and for Ask** | A: nothing leaves |
| 2 | Invented data only, or real data later? Who may say yes for real data? | Invented only |
| 3 | May a question leave, and in which of the three ways? | No |
| 4 | Which provider, after its pages were read again on that day? Is it acceptable that no country can be chosen? | None |
| 5 | Is Groq acceptable at all, with a setting that somebody has to switch on and check? | No |
| 6 | May Qwen be tested, though it is a preview without the usual data agreement? | No |
| 7 | How are people told and asked: once, for each file, or each time? | They aren't asked, so AI stays off |
| 8 | Which findings must be fixed first? Suggested: 5 and 8 before any call, 1 to 7 before real data | All of them |
| 9 | How long are records and saved replies kept? | No rule |
| 10 | Is $0 still the limit? Then no plan with a payment method | Yes |

## 12 Conclusion

**Verity isn't ready to send real data to an AI provider.** Findings 1 to 4 are reasons of their own, and the owner hasn't decided.

**It is ready for that decision.** What would leave, what stays, what each provider says and what is missing are written down here.

**A test with invented data** carries little privacy risk, but still needs its own yes, the accounts and keys, a provider class, one shared limit, and the settings in finding 5.

**M2, M5 and M6 stay open.** No real model has been tested, so nothing is known about the quality of its answers. AI stays off, and people keep the three decisions they make today. The next steps are in [Is V3 ready to be released?](release-readiness.md)
