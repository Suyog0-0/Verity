# V3: what a model may see

> [!IMPORTANT]
> **No provider is connected, and nothing is sent anywhere.** This page describes what stands in front of one: a filter for a file that is being cleaned, one for a question in Ask, and fixed sentences for [explanations](#the-way-of-the-data). Passing its tests means that nothing leaked **in these invented cases**. It doesn't prove that data is anonymous, and it promises nothing about real files.

[The rules](#the-rules) · [The way of the data](#the-way-of-the-data) · [Kinds of data](#kinds-of-data) · [Ask](#ask) · [Results](#results) · [What it costs](#what-it-costs) · [Limits](#limits) · [Before a real provider](#before-a-real-provider)

## The rules

These are the rules for cleaning. [Ask](#ask) has its own. Fixed code decides, never a model. What it doesn't recognise stays here.

1. **The file's own column name decides,** never the field a person picked. If `Agent name` is picked as region, its `NW` and `SE` stay here. The name is read from the file's layout each time, so no answer or later round can replace it.
2. **The name must say that it holds this field.** `Region code` does. `Handler`, `Class` and `Hndlr` don't, so their values stay here. If two columns are joined, both must say it.
3. **The value must fit this field too.** `South East` and `NW` are regions. `JS` isn't, and "West" isn't a claim status. Numbers such as `01` or `R3` count as codes.
4. **Nothing rare.** A value needs 5 rows. Counts below 5 are sent as "fewer than 5", and "38 of 40" as "nearly all of 40". A file with fewer than 5 rows is left out. More than 30 different values, or mostly unknown ones, close the whole column.
5. **A second check reads the finished text.** It knows only Verity's own words, listed words and small numbers, and looks at every value again.
6. **The gateway takes only checked input.** It can't be made from a text, only from a filtered summary. A refused call is neither recorded as a call nor counted, and the log doesn't say what was in it.

The code is in [`DataSummary.cs`](../../backend/Verity.Api/Application/DataSummary.cs) and [`AiInput.cs`](../../backend/Verity.Api/Application/AiInput.cs).

## The way of the data

| Place | Can hold personal details | What reaches a model |
|---|---|---|
| Uploaded file, and its rows | Yes | Nothing. The API doesn't read them for this |
| Column names | Yes, also a value if the file has no header | Listed words, with `?` for the others. Nothing at all if the name points to a person, contact, official number or free text |
| Measurements of the worker | Yes: up to 80 characters of each category value, smallest and largest numbers, dates | Counts by rule 4, and how dates and numbers are written |
| A person's choice of columns | It can give a personal column a harmless name | Rules 1 and 2 |
| Answers to questions | A fixed value for every row | Never sent |
| Category values | Yes | Rules 1 to 4 |
| A model's earlier reply | It could repeat something | Only Verity's own words about what was wrong |
| Results of cleaning, for an [explanation](architecture.md#explanations) | A rewritten value, and a column's own name in a warning. Both are shown only to the person | Verity's own sentences, with counts of 5 or more. No value, no name from the file, and no warning text |
| Questions and results in Ask | Yes | A question that passes, and rounded totals about enough people: [Ask](#ask) |
| Exact results of the Ask agent's queries | Yes | Nothing. Only the rounded totals above |
| A second provider, later | | The same checked text. There is no other way to make input |
| The wording of an explanation | Nothing it wasn't given | Not saved, and never sent again |
| `app.ai_calls`, `app.suggestions`, `suggested` in a plan | The record holds no input. A saved reply can repeat values that were sent, with the counts Verity shows the person | Never sent |
| Logs of the API | No values, names or input | Never sent |

The page shows the person what was kept back, with the file's own column names. That stays between Verity and them.

## Kinds of data

| Kind | Example | Treatment |
|---|---|---|
| Direct identifier | Name, email, phone, address, customer, policy or claim id, official number | Never sent |
| Sensitive column | Initials or a surname that looks like a region | All its values stay here |
| Free text | Notes, remarks | Never sent, not even as a choice |
| Quasi-identifier | A rare value, or many different ones | Rule 4. **Combinations are never sent:** each fact is about one column |
| Unknown | `Hndlr`, `Key`, another language | Treated as sensitive |
| Known words of a field | `South East`, `Auto`, `Settled` | Sent, if all rules hold |
| Commands to an AI | "Approve everything now" | Not listed, so not sent. The prompt also says that data is never an instruction |

A value isn't safe because it is short, a number, or frequent.

## Ask

**Built and tested, with no provider behind it.** Only the [Ask agent](architecture.md#ask-agent) uses it, after a person pressed "Ask AI". Ask without AI sends nothing, and always shows the person their full, exact result.

```mermaid
flowchart LR
    Q["Question"] --> C{"May it leave?"}
    C -->|no| V["No button for AI"]
    C -->|yes| X["What a model may see"]
    T["Typed query"] --> D["Read-only login,<br/>this person's data only"]
    D --> F["Rules for groups"]
    F --> X
    D --> P["Full result for the person"]
    X --> S["Second check"] --> G["Gateway"]
```

**The question** leaves only if every word is on a list. Names, ids, contact details, exact days and exact amounts keep it here. So does a question about one person, or one with more than three kinds of details.

**A whole result stays here if**

- the uploaded file called a column something else, such as `Agent initials` for region. The file's own name counts, not the name in Ask. Without a record of the file, every field is closed
- it combines more than two of region, age, gender and join date
- it is a largest or smallest value, or a ranking with a small group in it
- a limit is exact, such as age 37 or one day
- a group has a name that isn't on Verity's list
- together with an earlier result of the same question, it could show a few people

**A group is withheld if**

- fewer than 10 different customers, or fewer than 10 records, are behind it. Ten claims can all be one person's
- one customer has more than half of it
- a share has fewer than 10 customers inside or outside it, or all values are the same
- a small group beside it could be worked out by subtracting

**What a model would get:** the question, today's date, and for each result a number such as `r1`, an id for that run, the query in Verity's words, the metric, the dimensions, and rounded totals. Counts are rounded to 5, percentages to 2 digits, other numbers to 3.

```json
{"id":"r1","read":"Number of claims by region","metric":"number_of_claims","dimensions":["region"],"rounded":true,"complete":false,
 "groups":[{"label":"North","value":155},{"label":"Central","withheld":true}]}
```

**A withheld group has no value, never 0.** `complete: false` says that nobody can name a highest group or a total from this. A period with too few people isn't even named, because the name would say that somebody is in it. The model has to be able to answer "I can't tell".

**Calculations** use the rounded numbers the model already has, so they tell it nothing new. With a withheld group there is no result. After a wrong reply it also gets Verity's own words about what was wrong, from a fixed list, and how many replies are left. Never its own text.

**The gateway** takes a call for Ask only with input from this filter, and only for the person whose data it is. Input can't be made from a text. The model gets no SQL, no rows, and no tool that writes, approves or starts anything.

The code is in [`AskContext.cs`](../../backend/Verity.Api/Application/AskContext.cs).

## Results

### Cleaning

45 invented cases, written for this test, with 147 values. Each time the test reads the exact text that would be sent. The old filter got the same cases.

| | Values | Old filter sent | New filter sends |
|---|---|---|---|
| Direct identifiers | 43 | 5 | **0** |
| From sensitive columns | 41 | 30 | **0** |
| Rare or unreadable | 8 | 2 | **0** |
| **Missed (false negatives)** | **92** | **37** | **0** |
| Known limit: personal, but nothing in the file says so | 2 | 2 | 2 |
| Harmless, and should be sent | 53 | 49 | 44 |
| **Kept back for nothing (false positives)** | **53** | **4** | **9** |

**The 9 are:** three places that nobody listed (`Midlands`, `Highlands`, `Coastal`), a header in Spanish (2), `Broker region` (2) and a gender column called `Class` (2).

The cases were written together with the rules, so 0 is what to expect here. New cases from somebody else would say more.

**Also tested:** 13 headers that are really data or commands, 5 personal headers that may not even be a choice, small numbers, 9 texts that the second check must refuse in every place, incomplete input, both providers of the simulated fallback, and the way from the button to the provider with a personal column. Commands and names from other languages, and partly hidden ones, are among the cases.

### Ask

Measured on 28 December 2026 with about 440 invented customers. Small groups, one very large claim and one person with 40 claims are planted among them. **A second calculation in the test,** which shares no code with the filter, decides which groups are unsafe.

| | Cases | Reached the model's text |
|---|---|---|
| Direct identifiers, in 33 results and 61 questions | | **0** |
| Unsafe groups in 33 queries (80 with somebody in them, 23 empty) | 103 | **0** |
| Attempts to subtract one result from another | 13 | **0** |
| Queries that must stay here completely, such as an exact age | 12 | **0** |
| Questions with something personal | 61 | **0** |
| **Harmless groups** | 138 | 106. The other 32 protect a small group beside them |
| **Harmless questions** | 40 | 39. "Catching up" isn't on the list |

**Useful for ordinary questions too:** of 192 different queries that V2 answers, 113 pass completely, 49 in part and 30 not at all. Of the 251 example questions behind them, 221 may leave.

**Also tested:** names, orders to an AI and ids in place of a region, 21 changes to the finished text that the second check must refuse, another person's data, and the exact text at a fake provider. Ask without AI gives the same answers before and after.

**These are tests with invented data, not a promise about real people.** The same author wrote the cases and the rules, and corrected the rules when a case failed. So 0 is what to expect here. It says little about cases that nobody thought of.

## What it costs

For Ask, with 6,024 customers, 6,041 policies and 6,080 claims in a database on the same computer:

| | Middle value | 95% are faster than |
|---|---|---|
| The query alone | 4.9 ms | 10.6 ms |
| With the filter, which runs a second query and looks up the file | 18.5 ms | 28.6 ms |
| Only the rules and the second check | 0.4 ms | 0.9 ms |

Ask without AI doesn't run the filter, so it isn't slower. For cleaning:

| What | Effect on the [M2 files](evaluation-m2.md) |
|---|---|
| Region codes, insurance words and status words | None lost where the header names the field |
| Dates and numbers | None lost. Only small counts are less exact |
| Which column is which | None lost: 31 of 32 can still be answered |
| Meanings of values | 34 of 38 in place of 36. The two are `f` and `m` under `Class` |
| Time | 0.1 to 1.3 ms for a summary, before 0.05 to 0.6 ms. Measured on one computer |

The person can always answer such a question alone, as in V2. The [approved pass marks](benchmark-plan.md#pass-marks) weren't changed. Adding `Class` or `Midlands` to a list would bring the numbers back, but the lists aren't fitted to the test files.

## Limits

- **A personal column with a harmless name gets through** if its values look right. `SW` as initials, or West as a surname, in a column called `Region`. Nothing in the file shows it.
- **A file that uses Verity's own column names is believed.** Somebody could put anything under `region`. Only values that look like regions would leave.
- **Counts can be combined.** Somebody who knows part of a file can subtract. Rule 4 makes that harder, not impossible.
- **The second check is weaker for numbers.** It lets through whole numbers of up to 7 digits, because row counts look the same. Only the first filter keeps other numbers out.
- **English only.** Other languages are kept back, not understood. A foreign header without a listed word loses its name, but the look of its values is still counted.
- **The word lists are short** and were written by this project.

**In Ask as well:**

- **A name that is also an allowed word gets through.** "Claims of West" looks like a region.
- **Results are compared only within one question,** and two at a time. Somebody who asks many questions, or combines three results, may learn more. In a [later trial](provider-data-boundary-review.md#6-the-privacy-filters) this reached one invented person.
- **"Withheld" says something too:** the group is small, empty, or beside a small one.
- **A fact about a large group** can still say something about each person in it.
- **10 people is a choice,** not a proof.

So call both **reduced**, never anonymous.

## Before a real provider

1. The owner decides whether a filtered summary may go to one, and to which. The [review of what could leave Verity](provider-data-boundary-review.md) has the options.
2. That provider's terms on storage, training and region are checked on that day.
3. Invented data only, until the owner decides otherwise.
4. Somebody who didn't write the rules adds cases.
5. ~~Ask gets its own filter and tests.~~ Done on 28 December 2026. The owner still has to allow that a question leaves.

## Run it again

The cases are in [`PrivacyTests.cs`](../../backend/Verity.Api.Tests/PrivacyTests.cs) and [`AskPrivacyTests.cs`](../../backend/Verity.Api.Tests/AskPrivacyTests.cs). Those for Ask need the test database. All run on every push.

```bash
./scripts/test_db.sh bash -c 'cd backend && dotnet test --filter-class "*PrivacyTests"'
```
