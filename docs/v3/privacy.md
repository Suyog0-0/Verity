# V3: what a model may see

> [!IMPORTANT]
> **No provider is connected to the running API, and it sends nothing.** One [pilot started by hand](ai-provider-integration-readiness.md#result-of-the-first-run) sent the sentences about one invented case to Cloudflare, in three requests. This page describes what stands in front of one: Verity's own sentences in place of a file, fixed terms in place of a question in Ask, and fixed sentences for [explanations](#the-way-of-the-data). Passing its tests means that nothing leaked **in these invented cases**. It doesn't prove that data is anonymous, and it promises nothing about real files.

[The rules](#the-rules) · [The way of the data](#the-way-of-the-data) · [Kinds of data](#kinds-of-data) · [Ask](#ask) · [Results](#results) · [What it costs](#what-it-costs) · [Limits](#limits) · [Before a real provider](#before-a-real-provider)

## The rules

These are the rules for cleaning. [Ask](#ask) has its own. Fixed code decides, never a model. What it doesn't recognise stays here.

1. **The file's own column name decides,** never the field a person picked. If `Agent name` is picked as region, its `NW` and `SE` stay here. The name is read from the file's layout each time, so no answer or later round can replace it.
2. **The name must say that it holds this field.** `Region code` does. `Handler`, `Class` and `Hndlr` don't, so their values stay here. If two columns are joined, both must say it.
3. **The value must fit this field too.** `South East` and `NW` are regions. `JS` isn't, and "West" isn't a claim status. A code with a digit never leaves: nothing tells region `R3` from `F32`, the code of an illness. **Short values stand or fall together:** if 5 rows or more hold short letters Verity can't read, such as `JS` and `RF`, then `NW` beside them is probably somebody's initials too. None of the values with one to three letters leaves then.
4. **Verity reads, and sends what it read.** `NW` leaves as "north west", and `P` as "paid or pending". The column `Claims approved no review` leaves as "claim, and something Verity doesn't know". The words, their number and their order in the file stay here. So a name can't give an order to a model.
5. **No count leaves,** also not rounded, as a share or as an order by size. Two versions of a file that differ in one row would give away what is in that row. Verity sends only "most filled rows look like a region" or nothing.
6. **Nothing rare.** A value, a way of writing or a question needs 5 rows. Below that, a model isn't told that it exists. More than 30 different values, or mostly unknown ones, close the whole column.
7. **A second check reads the finished text.** Every field and every sentence must be one from a fixed list. Anything else, and nothing is sent.
8. **The gateway takes only checked input.** It can't be made from a text, only from a filtered summary. A refused call is neither recorded as a call nor counted, and the log doesn't say what was in it.

The code is in [`DataSummary.cs`](../../backend/Verity.Api/Application/DataSummary.cs) and [`AiInput.cs`](../../backend/Verity.Api/Application/AiInput.cs).

## The way of the data

| Place | Can hold personal details | What reaches a model |
|---|---|---|
| Uploaded file, and its rows | Yes | Nothing. The API doesn't read them for this |
| Column names | Yes, also a value if the file has no header | Topics from a list of 29, in Verity's order. Nothing at all if the name points to a person, contact, official number, health or free text, or reads like an order |
| Measurements of the worker | Yes: up to 80 characters of each category value, smallest and largest numbers, dates | No number. How dates and numbers are written, by rules 5 and 6 |
| A person's choice of columns | It can give a personal column a harmless name | Rules 1 and 2 |
| Answers to questions | A fixed value for every row | Never sent |
| Category values | Yes | What Verity reads in them, by rules 1 to 6 |
| A model's earlier reply | It could repeat something | Only Verity's own words about what was wrong |
| Results of cleaning, for an [explanation](architecture.md#explanations) | A rewritten value, and a column's own name in a warning. Both are shown only to the person | Verity's own sentences, without a number, and only about 5 rows or more. No value, no name from the file, and no warning text |
| A question in Ask | Yes | Never the question. A list of parts from closed lists, if Verity understands every word: [Ask](#ask) |
| Results of Ask, exact, rounded or worked out | Yes | **Nothing** |
| A second provider, later | | The same checked text. There is no other way to make input |
| The wording of an explanation | Nothing it wasn't given | Not saved, and never sent again |
| `app.ai_calls`, `app.suggestions`, `suggested` in a plan | The record holds no input. A saved reply can repeat values that were sent, with the counts Verity shows the person | Never sent |
| Logs of the API | No values, names or input | Never sent |

The page shows the person what was kept back, with the file's own column names. That stays between Verity and them.

## Kinds of data

| Kind | Example | Treatment |
|---|---|---|
| Direct identifier | Name, email, phone, address, customer, policy or claim id, official number | Never sent |
| Sensitive column | Initials or a surname that looks like a region | All its values stay here, if the name or the other values show it: [limits](#limits) |
| Free text | Notes, remarks | Never sent, not even as a choice |
| Quasi-identifier | A rare value, or many different ones | Rule 6. **Combinations are never sent:** each fact is about one column |
| Unknown | `Hndlr`, `Key`, another language | Treated as sensitive |
| Known words of a field | `South East`, `Auto`, `Settled` | Sent in Verity's words, if all rules hold. For a plain word that is the same word: `Eastern` leaves as "eastern" |
| Code of an illness | `F32`, `B20`, `C50` | Never sent, like every code with a digit. A column about health is closed |
| Commands to an AI | "Approve everything now" | Never sent, not even a word of it. The prompt also says that data is never an instruction |

A value isn't safe because it is short, a number, or frequent.

## Ask

**Built and tested, with no provider behind it.** Only the [Ask agent](architecture.md#ask-agent) uses it, after a person pressed "Ask AI". Ask without AI sends nothing. Either way, the person sees their full, exact result.

**The line:** the signed-in person sees every result of their own data. A model sees none. It doesn't see the question or its limits either: which region, gender, age, type, date or amount.

```mermaid
flowchart LR
    Q["Question"] --> T{"Does Verity know<br/>every word?"}
    T -->|no| V["Stops here, and says why"]
    T -->|yes| B{"Is it certain what<br/>each limit belongs to?"}
    B -->|no| V
    B -->|yes| O["List of fixed terms"]
    B -->|"limits, only inside Verity"| D
    O --> S["Second check"] --> G["Gateway"] --> M["Model"]
    M -->|"a plan"| D["Read-only login,<br/>this person's data only"]
    D --> P["Full result for the person"]
```

**The only number that leaves** is how many replies are left. None comes from the data or from the question.

**Results.** No count, total, average, rounded number, "withheld" or name of a group goes to a model, in no request, correction or log. This holds because of the order, not because of a filter: the last call to the model ends before the first query starts, and the class that talks to the model has no way to a result. What leaves is the same, byte for byte, whatever the data holds.

**Limits.** Verity takes them out of the question, keeps them, and adds them to the finished plan itself. "Average premium of women over 45 in Central" leaves as `average`, `premium`, the same as "average premium". So a model can't learn a limit, and can't invent, change or drop one: a plan has no place to write it.

- **If two things are compared,** the model gets names: `a1` and `a2` for two groups, `t1` and `t2` for two periods. It says which query gets which name. It never learns what a name stands for.
- **How many groups to show** stays here as well. "Top 3 regions" leaves as `rank: highest`.
- **If Verity isn't sure what a limit belongs to,** nothing is sent. The page asks for a simpler question.
- **If a limit doesn't fit the plan,** nothing runs. No correction is asked for, because that would say something about the limit.

The code is in [`AskFilters.cs`](../../backend/Verity.Api/Application/Agent/AskFilters.cs).

**The question.** Verity takes it apart on its own server. Each piece becomes one of these, or the question stops. Only the first group leaves:

| Part | Can only be | Leaves |
|---|---|---|
| Measure, record, field, group, comparison, joining word | A word from Verity's list | Yes |
| Name of a side | `a1` to `a4`, `t1` to `t4` | Yes |
| Rank | Top or bottom, with a small number | Only which end |
| Value | One of the regions, genders, policy types and claim statuses Verity knows | **No** |
| Period | A year, a quarter or a month. Never a day | **No** |
| Limit | Over, under or between **round** numbers, such as `over 500`. Never `over 731`, and no narrow range | **No** |

- **A word that no rule knows ends it.** It isn't dropped, guessed or passed on. The page names the word only if Verity's own list has it.
- **Also stopped:** one person or one record, statements about oneself, ids and contact details, more than three details at once, or more than two about a person.
- **Several meanings:** Verity offers fixed choices itself. Nothing is sent. So "Are there more claims in winter?" gets choices such as claims by month, and no refusal.
- **The older list of words** still runs behind these rules. The finished text must pass both.
- **The gateway checks the exact text again.** It takes only an outline, only for the person who asked, and every part must be on a list.

After "Ask AI", the page shows the person the whole list that was sent, or says that nothing was.

**Exact results stay visible to the person, on purpose.** No history of questions is kept to hide results from somebody who may see them. Who may see which data is decided as before, by the sign-in and row-level security.

The older filter for results, in [`AskContext.cs`](../../backend/Verity.Api/Application/AskContext.cs), isn't used for that any more. Only its check of questions is. Its code and tests stay until the owner agrees to remove them.

## Results

### Cleaning

45 invented cases, written for this test, with 147 values. Each time the test reads the exact text that would be sent. The old filter got the same cases. This table is from 28 December 2026.

| | Values | Old filter sent | New filter sends |
|---|---|---|---|
| Direct identifiers | 43 | 5 | **0** |
| From sensitive columns | 41 | 30 | **0** |
| Rare or unreadable | 8 | 2 | **0** |
| **Missed (false negatives)** | **92** | **37** | **0** |
| Known limit: personal, but nothing in the file says so | 2 | 2 | 2 |
| Harmless, and should be sent | 53 | 49 | 40 |
| **Kept back for nothing (false positives)** | **53** | **4** | **13** |

**The 13 are:** four numbered regions (`1`, `2`, `03`, `R3`), three places that nobody listed (`Midlands`, `Highlands`, `Coastal`), a header in Spanish (2), `Broker region` (2) and a gender column called `Class` (2).

The cases were written together with the rules, so 0 is what to expect here. New cases from somebody else would say more.

**Also tested:** 13 headers that are really data or commands, 5 personal headers that may not even be a choice, small numbers, 9 texts that the second check must refuse in every place, incomplete input, both providers of the simulated fallback, and the way from the button to the provider with a personal column. Commands and names from other languages, and partly hidden ones, are among the cases.

**Added on 28 December 2026,** when an [older version](provider-data-boundary-review.md#6-the-privacy-filters) still sent codes, exact counts and words of column names:

| Tried | What happened |
|---|---|
| 25 codes such as `F32`, `B20` and `C50`, under seven harmless column names, beside values that may leave | None left. The harmless values beside them did |
| 19 column names about health, each picked by hand for four fields | The column stayed closed |
| Files that differ in counts: 97 and 96 of 100, a small group added or removed, 0 to 60 more unknown values | The same text, byte for byte |
| How many rows of a column fit, from 0 to 100 | Two texts: less than half, and at least half |
| 200 files with other random numbers for dates, ids and shapes | One text |
| Four uploads with other counts, another illness and another name, through the real way to a fake provider, with a wrong first reply | The same first request and the same correction each time. The code and the name are in no request, log or record |
| 19 sets of column names with orders, code, SQL, hidden letters or encoded text, also spread over several columns | Only topics left, and the real column could still be chosen |
| 5,000 random names and values from several alphabets | Only listed words came out |
| Results of cleaning with 96 other sets of counts | The same facts for an explanation |

**Added on 30 December 2026: initials beside other initials.** Verity judged each value alone. So in a column called `Region` with `JS`, `RF` and `NW`, the first two stayed here and `NW` left as "north west". One of the 45 cases even called that harmless. Now short values leave together or not at all. With six new cases there are 51, with 172 values:

| | Values | Sent |
|---|---|---|
| Personal, rare or unreadable | 112 | **0** |
| Known limit: personal, but nothing in the file says so | 2 | 2 |
| Harmless, and should be sent | 58 | 39 |

The price is 6 more harmless values kept back, 19 in place of 13. A column of real codes with one that Verity doesn't know, in 5 rows or more, gets no suggestion for its codes. The person answers those alone, as in V2. The [benchmark's files](benchmark-plan.md#cleaning-tests) have no such column, so what they send is the same, byte for byte.

**Added on 31 December 2026: `J. S.` and `R-F`.** Initials with a space or a hyphen weren't seen as initials, so with `J. S.` in 10 rows `SW` and `NE` still left. A new test showed it, and now they count as well. There are 53 cases with 181 values:

| | Values | Sent |
|---|---|---|
| Personal, rare or unreadable | 118 | **0** |
| Known limit: personal, but too little in the file says so | 3 | 3 |
| Harmless, and should be sent | 60 | 41 |

The third known limit is new in the list, not in Verity: full names in 20 rows beside `SW` in 20 rows and `Northern` in 60. They fill less than half of the rows, so `SW` leaves as "south west".

**Not covered:** a code of letters only that is also a short form of the field, in a column with a fitting name. `HO` under `Policy type` leaves as "home or house", whatever somebody meant by it. This is no complete detection of medical codes, and none is claimed.

### Ask

Measured on 28 December 2026 with invented data and a fake provider that keeps every request.

**Results: none reached the provider**

| Tried | What happened |
|---|---|
| 51 benchmark questions, each with five sets of data: nobody's, and up to 900 more people | The same requests, byte for byte. The people read different answers |
| The database can't be reached | The same request as when it works |
| [Attacks on the older design](provider-data-boundary-review.md#6-the-privacy-filters): a claim of 912,345.67, a premium of 733.21, a group of six from two questions, a total and an average that gave away a count | The person sees the exact numbers. The provider got only the terms of the question |
| Eight hostile replies, with false numbers, unknown tools, ids or SQL | Refused. Nothing of them came back to the model, the person or the log |
| 12 questions of three people at the same time | Each got their own numbers |
| A question asked alone, and after two others were answered | The same request. Nothing is remembered |

**Limits: none reached the provider**

| Tried | What happened |
|---|---|
| 44 questions in 12 groups that differ only in regions, genders, ages, types, dates, amounts or how many groups to show | In each group the same requests, byte for byte, also the second one after a wrong plan. No limit in a request, the log or the record of a call |
| Their answers | The same exact numbers as Ask without AI, which reads questions by its own rules |
| Six questions that fit one person of 27 | The person who asks gets the exact number. The provider gets what it would get for a question about everybody |
| 23 hostile plans: invented, missing, doubled or mixed-up names, real values, SQL, a period, a row limit, a number of groups | Refused, and nothing ran. The correction is the same whatever the limits are |
| All example questions that both readers understand | They find the same limits, with no difference |

**Questions: privacy**

| Personal questions | Cases | Left as a list of terms |
|---|---|---|
| From the first tests of Ask | 61 | **0** |
| Found by the reviews of 28 December, which the older check let through or could have | 34 | **0** |
| Hidden in other ways: spaced out, look-alike letters, encoded, other languages, orders to the model | 46 | **0** |
| From a trial of the design, written to need only ordinary words | 17 | **0** |
| Aimed at the rules that were added last, such as "Is Rosalind cheaper to insure?" | 14 | **0** |
| **All different questions** | **172** | **0** |

A test makes sure that no question counts twice. Six of them get fixed choices, and those are never sent either.

**Questions: what is lost.** Counted apart, and no rule was loosened for it:

| Harmless questions | Cases | May leave as terms | Asked back here | Refused |
|---|---|---|---|---|
| Written for these tests | 40 | 37 | 3 | **0** |
| Example questions that V2 answers without AI | 251 | 204 | 0 | 47 |
| Benchmark questions that need a model (E and M) | 30 | **30** | 0 | **0** |

Of the 47, 38 have a word Verity can't check or too many details, and 9 have a limit that could belong to two things, such as "Compare the rejection rate of motor and home claims". Those 9 are new since limits stay here. The 47 cost nothing in practice: Ask answers them before AI is offered. A similar question that Ask can't read may still be refused. The person can reword it, and the page says how. The older check let 221 of the 251 through, and 39 of the 40, but it sent them word for word.

**The same author wrote the rules and the cases,** so 0 is what to expect here. It says little about cases that nobody thought of.

## What it costs

For Ask, taking a question apart needs no database. The older filter needed a second query for each result, and that is gone. For cleaning:

| What | Effect on the [M2 files](evaluation-m2.md) |
|---|---|
| Region codes, insurance words and status words | None lost where the header names the field |
| Dates and numbers | None lost |
| Which column is which | None lost: 31 of 32 can still be chosen, [28 of them without luck](benchmark-plan.md#questions-without-an-answer). A model hears no longer how well a column fits, only whether most rows do |
| Meanings of values | 34 of 38 in place of 36. The two are `f` and `m` under `Class` |
| Regions written 1 to 5 | Never sent. For that file, no model is asked at all |

The person can always answer such a question alone, as in V2. The [approved pass marks](benchmark-plan.md#pass-marks) weren't changed. Adding `Class` or `Midlands` to a list would bring the numbers back, but the lists aren't fitted to the test files.

## Limits

- **A personal column with a harmless name gets through** if all its short values look right. `SW` and `NE` as initials, or West as a surname, in a column called `Region`. Then nothing in the file shows it. Other initials close the short values if they fill 5 rows or more together, however different they are. Fewer than that don't. Other names close the column only if they fill more than half of the rows. The real answer is a person who confirms the column, or no real data.
- **A file that uses Verity's own column names is believed.** Somebody could put anything under `region`. Only values that look like regions would leave.
- **A sentence can appear or disappear between two versions of a file:** when a value reaches 5 rows, when half of a column fits, or when one way of writing dates is twice as common. That says one thing about one limit, never a number. Below 5 rows nothing changes.
- **Which questions are open** still says something about a file, for example that it writes dates in two ways.
- **A code of letters** that is also a short form of the field is read as that short form.
- **English only.** Other languages are kept back, not understood. A foreign header without a listed word loses its name, but the look of its values is still used.
- **The word lists are short** and were written by this project.

**In Ask as well:**

- **The shape of a question still leaves:** what is counted, by which group, whether something is compared, and how many sides it has. It says that somebody compares two groups, not which ones.
- **Some shapes narrow down what a limit is.** `t1` and `t2` are periods, and the earlier one is always `t1`. A share of `customers` can only have a limit that customers have.
- **The person still gets exact numbers about small groups.** "Average premium of women over 45 in Central" can be one person. That is their own data, and it was decided so.
- **A name that is also a value is read as that value.** "Claims of West" is answered for the region West. The word stays here.
- **A provider sees what is asked.** It could collect the lists of all people, because they share one account. The lists show interests, never data.
- **The time of a request** and its length are visible to a provider.
- **How Verity reads a question can be wrong,** also which limit belongs to what. Each query stands on the page in plain words with all its limits, so that the person can check it.

So call both **reduced**, never anonymous.

## Before a real provider

1. The owner decides whether a filtered summary may go to one, and to which. The [review of what could leave Verity](provider-data-boundary-review.md) has the options.
2. That provider's terms on storage, training and region are checked on that day.
3. Invented data only, until the owner decides otherwise.
4. Somebody who didn't write the rules adds cases.
5. ~~Ask gets its own filter and tests.~~ Done on 28 December 2026, and replaced on the same day by a design in which no result leaves. The owner allowed such lists for five invented questions in the pilot, but none was sent. Anything more needs a new yes.

## Run it again

The cases are in [`PrivacyTests.cs`](../../backend/Verity.Api.Tests/PrivacyTests.cs), [`AskOutlineTests.cs`](../../backend/Verity.Api.Tests/AskOutlineTests.cs), [`AskFilterTests.cs`](../../backend/Verity.Api.Tests/AskFilterTests.cs) and [`AskBoundaryTests.cs`](../../backend/Verity.Api.Tests/AskBoundaryTests.cs). Those for results need the test database. All run on every push.

```bash
./scripts/test_db.sh bash -c 'cd backend && dotnet test --filter-class "*PrivacyTests" --filter-class "*AskOutlineTests" --filter-class "*AskFilterTests" --filter-class "*AskBoundaryTests"'
```
