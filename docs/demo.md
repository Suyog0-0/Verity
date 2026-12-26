# Demo script

A tour of the live app in about five minutes: what to open, and what to say. All the data is invented, and nothing in the tour changes it.

## Before you start

1. Open [verity-suyog.vercel.app](https://verity-suyog.vercel.app) at least two minutes early. Verity sleeps when nobody uses it, and waking up can take about a minute.
2. Sign in before you share your screen.
3. Keep the [README](../README.md) open in another tab. Its pictures show the same pages, in case the connection fails.

> [!WARNING]
> This is the live database. Don't select **Finish batch**, **Revise batch**, **Approve** or **Reject** during a demo. A decision can't be changed later. Leave the batches **On hold** and the one **Awaiting review** as they are, and never start a worker for the live project to show something.

## The tour

| Time | Do | Say |
|---|---|---|
| 0:00 | Show **Batches** | "Insurance files arrive messy: dates in five styles, missing values, copies. Verity cleans a copy with fixed rules, asks when something is unclear, and a person approves. The large heading says whether anything needs me." |
| 0:30 | Point at the tally marks in the list | "Each mark fills up in five steps: upload, finish, prepare, review and load." |
| 0:45 | Open the **Loaded** batch and go to **What happened to every row** | "17,631 rows came in. 472 couldn't be fixed safely and were set aside, and 70 were copies. That leaves 17,089. Every row is accounted for, and none disappears silently." |
| 1:30 | Go to **Before and after**, then **Claims**, then **Changed** | "The original date is crossed out beside the new one, and the reason is at the end of the row. The uploaded file itself is never changed." |
| 2:15 | Select **Set aside** | "Verity doesn't guess. These rows keep their original values, are never used, and each one says why." |
| 2:45 | Select **Ask** at the top, then the example *What share of claims is rejected in each region?* | "No AI model takes part. Verity reads the question with its own rules, builds the query, checks it, then runs it with a login that can only read." |
| 3:30 | Point at the sentence, the chart and the table | "East is highest at 17.19%, and West is lowest at 13.83%. The text below says how the question was understood, so I can check it." |
| 4:00 | Open **The query that was run** | "Nothing is hidden. Anyone who knows SQL can check the answer." |
| 4:30 | Stop here and take questions | "The website and the API run at no cost. Cleaning and loading are started by hand for now, so no batch is processed by itself." |

The percentages belong to the data loaded on 22 December 2026. If another batch has been loaded since, read the numbers from the screen.

## If there is time: show the workers

This runs one made-up batch through cleaning, approval, loading and email on your own computer, with test data and no way to reach the live project. It needs Docker Desktop. Do the first command well before the demo, because the very first start takes several minutes. The [developer guide](development.md#5-run-the-workers-on-your-computer) has the details.

| Command | What it shows |
|---|---|
| `./scripts/workers.sh start` | Starts the three workers |
| `./scripts/workers.sh try` | A line for each step that worked, then `PASSED` |
| `./scripts/workers.sh stop` | Stops them and keeps the test data |

## If something goes wrong

| What happens | What to do |
|---|---|
| The first page is slow | Say that the free server is waking up, and wait about a minute |
| An answer fails or takes long | Select **Try again**. If it still fails, show the [picture of the answer](assets/verity-ask-answer.webp). It comes from test data, so its numbers differ a little |
| Nothing loads at all | Continue with the pictures in the [README](../README.md) |

## Questions people ask

| Question | Short answer |
|---|---|
| Does it use AI? | Not at present. Fixed rules clean the files and read the questions, and nothing is sent to an AI model. [How Ask works](learn/technical/ask.md) |
| Can a question change or delete data? | No. Its query must pass a checker and runs with a login that can only read |
| Can anything be loaded without a person? | No. The database refuses to load anything a person didn't approve |
| What if the data can't answer the question? | It says why there is no answer, and doesn't guess. If a question has two meanings, it asks which one |
| Is this real customer data? | No, a script made all of it |
| What isn't finished? | The workers aren't hosted. The [phase summary](learn/phase-summary.md#final-outcome) lists everything that is open |
