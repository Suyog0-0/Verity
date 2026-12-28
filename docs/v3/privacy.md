# V3: what a model may see

> [!IMPORTANT]
> **No provider is connected, and nothing is sent anywhere.** This page describes what stands in front of one: a filter for a file that is being cleaned, fixed terms in place of a question in Ask, and fixed sentences for [explanations](#the-way-of-the-data). Passing its tests means that nothing leaked **in these invented cases**. It doesn't prove that data is anonymous, and it promises nothing about real files.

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
| Sensitive column | Initials or a surname that looks like a region | All its values stay here |
| Free text | Notes, remarks | Never sent, not even as a choice |
| Quasi-identifier | A rare value, or many different ones | Rule 4. **Combinations are never sent:** each fact is about one column |
| Unknown | `Hndlr`, `Key`, another language | Treated as sensitive |
| Known words of a field | `South East`, `Auto`, `Settled` | Sent, if all rules hold |
| Commands to an AI | "Approve everything now" | Not listed, so not sent. The prompt also says that data is never an instruction |

A value isn't safe because it is short, a number, or frequent.

## Ask

**Built and tested, with no provider behind it.** Only the [Ask agent](architecture.md#ask-agent) uses it, after a person pressed "Ask AI". Ask without AI sends nothing. Either way, the person sees their full, exact result.

**The line:** the signed-in person sees every result of their own data. A model sees none, and doesn't see the question either.

```mermaid
flowchart LR
    Q["Question"] --> T{"Does Verity know<br/>every word?"}
    T -->|no| V["Stops here, and says why"]
    T -->|yes| O["List of fixed terms"]
    O --> S["Second check"] --> G["Gateway"] --> M["Model"]
    M -->|"a plan"| D["Read-only login,<br/>this person's data only"]
    D --> P["Full result for the person"]
```

**The only numbers that leave** are from the question or from Verity: round limits, years, months, how many groups to show, today's date and how many replies are left. None comes from the data.

**Results.** No count, total, average, rounded number, "withheld" or name of a group goes to a model, in no request, correction or log. This holds because of the order, not because of a filter: the last call to the model ends before the first query starts, and the class that talks to the model has no way to a result. What leaves is the same, byte for byte, whatever the data holds.

**The question.** Verity takes it apart on its own server. Each piece becomes one of these, or the question stops:

| Part | Can only be |
|---|---|
| Measure, record, field, group, comparison, joining word | A word from Verity's list |
| Value | One of the regions, genders, policy types and claim statuses Verity knows |
| Period | A year, a quarter or a month. Never a day |
| Limit | Over, under or between **round** numbers, such as `over 500`. Never `over 731`, and no narrow range |
| Rank | Top or bottom, with a small number |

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
| Example questions that V2 answers without AI | 251 | 213 | 0 | 38 |
| Benchmark questions that need a model (E and M) | 30 | **30** | 0 | **0** |

The 38 cost nothing in practice: Ask answers them before AI is offered. A similar question that Ask can't read may still be refused. The person can reword it, and the page says how. The older check let 221 of the 251 through, and 39 of the 40, but it sent them word for word.

**The same author wrote the rules and the cases,** so 0 is what to expect here. It says little about cases that nobody thought of.

## What it costs

For Ask, taking a question apart needs no database. The older filter needed a second query for each result, and that is gone. For cleaning:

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

- **A list of terms isn't anonymous.** "Average premium, women, over 70, Central" can point to one person in a small place. The limits on details make that rarer, not impossible.
- **A name that is also a value gets through as that value.** "Claims of West" leaves as `region: West`.
- **A person can type a result into the next question.** A round number, such as "over 500", is allowed, and Verity can't know where it comes from.
- **A provider sees what is asked.** It could collect the lists of all people, because they share one account. The lists show interests, never data.
- **The time of a request** and its length are visible to a provider.
- **How Verity reads a question can be wrong.** Then the plan answers a different one. The page shows both.

So call both **reduced**, never anonymous.

## Before a real provider

1. The owner decides whether a filtered summary may go to one, and to which. The [review of what could leave Verity](provider-data-boundary-review.md) has the options.
2. That provider's terms on storage, training and region are checked on that day.
3. Invented data only, until the owner decides otherwise.
4. Somebody who didn't write the rules adds cases.
5. ~~Ask gets its own filter and tests.~~ Done on 28 December 2026, and replaced on the same day by a design in which no result leaves. The owner still has to allow that a list of terms goes to a provider.

## Run it again

The cases are in [`PrivacyTests.cs`](../../backend/Verity.Api.Tests/PrivacyTests.cs), [`AskOutlineTests.cs`](../../backend/Verity.Api.Tests/AskOutlineTests.cs) and [`AskBoundaryTests.cs`](../../backend/Verity.Api.Tests/AskBoundaryTests.cs). Those for results need the test database. All run on every push.

```bash
./scripts/test_db.sh bash -c 'cd backend && dotnet test --filter-class "*PrivacyTests" --filter-class "*AskOutlineTests" --filter-class "*AskBoundaryTests"'
```
