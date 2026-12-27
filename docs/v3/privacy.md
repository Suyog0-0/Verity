# V3: what a model may see

> [!IMPORTANT]
> **No provider is connected, and nothing is sent anywhere.** This page describes the filter that stands in front of one. Passing its tests means that nothing leaked **in these invented cases**. It doesn't prove that data is anonymous, and it promises nothing about real files.

[The rules](#the-rules) · [The way of the data](#the-way-of-the-data) · [Kinds of data](#kinds-of-data) · [Results](#results) · [What it costs](#what-it-costs) · [Limits](#limits) · [Before a real provider](#before-a-real-provider)

## The rules

Fixed code decides, never a model. What it doesn't recognise stays here.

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
| Questions and results in Ask | Yes | **Nothing.** Ask has no filter for a model, so the gateway refuses every call for it. M5 has to build one |
| Tool results | Yes | Nothing. No tools exist yet |
| A second provider, later | | The same checked text. There is no other way to make input |
| `app.ai_calls`, `app.suggestions` | The record holds no input. A saved reply can repeat values that were sent | Never sent |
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

## Results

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

## What it costs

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

So call the summary **reduced**, never anonymous.

## Before a real provider

1. The owner decides whether a filtered summary may go to one, and to which.
2. That provider's terms on storage, training and region are checked on that day.
3. Invented data only, until the owner decides otherwise.
4. Somebody who didn't write the rules adds cases.
5. Ask gets its own filter and tests before any question leaves.

## Run it again

The cases are in [`PrivacyTests.cs`](../../backend/Verity.Api.Tests/PrivacyTests.cs). They need no database, and run on every push.

```bash
cd backend && dotnet test --filter-class "*PrivacyTests"
```
