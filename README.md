<div align="center">

<img src="docs/assets/verity-hero.svg" width="100%" alt="Verity turns messy insurance data into information you can trust. Every row is accounted for, and humans approve.">

<br>

**Verity cleans up insurance files, shows you what changed, and answers your questions about them.**

### [Open Verity →](https://verity-suyog.vercel.app)

</div>

## What you can do

- **Clean your files.** Verity fixes a copy of your customer, policy and claim files and leaves the originals alone.
- **Stay in control.** Cleaned data is only used after a person approves it.
- **Get answers.** Ask a question in plain English, with no formulas or code.

## Explore Verity

### Batches

See all your sets of files, called batches, and what each one needs next.

<img src="docs/assets/verity-batches.webp" width="100%" alt="The Batches page. Six batches need attention, each with its next step, above the list of all batches.">

### Cleaning plan

Answer what only you can know, then approve or change the plan. Nothing is cleaned before that.

<img src="docs/assets/verity-plan.webp" width="100%" alt="The cleaning plan, with what would be rewritten, what would be held back, and buttons to approve it, ask for changes or reject it.">

### Review

Open a batch to see how many rows are clean, and how many were left out and why.

<img src="docs/assets/verity-review-summary.webp" width="100%" alt="What happened to every row: of 17,631 rows received, 858 were set aside and 70 copies removed, leaving 16,703 clean rows.">

### Before and after

Compare the original rows with the cleaned ones and see the reason for every change.

<img src="docs/assets/verity-review-rows.webp" width="100%" alt="Before and after, with each original region or date crossed out beside its corrected form and a reason.">

### Ask

Type a question about your data and get a short answer with a table and, when it helps, a chart.

<img src="docs/assets/verity-ask-answer.webp" width="100%" alt="The answer to What share of claims is rejected in each region, with a one-sentence result, a bar chart and a table.">

## How to use Verity

1. **[Open Verity](https://verity-suyog.vercel.app)** and sign in with the account your administrator gave you.
2. Choose a batch, or select **New batch** to add your own files.
3. Look through the results and check what changed.
4. Select **Ask** at the top and type a question, such as *"How many claims were made each month in 2025?"*
5. Point at the chart or tap it to see exact numbers.

> [!IMPORTANT]
> Verity is a learning project and all its data is invented, also in these pictures, so please don't upload real personal or insurance data.

## Versions

| Version | What it is | State |
|---|---|---|
| [V1](docs/versions.md#v1-ai-assisted-original) | The original. AI models suggested fixes and wrote the queries for Ask | Replaced by V2 |
| **[V2](docs/versions.md#v2-deterministic-platform)** | **The version you can use.** Fixed rules instead of AI, and a person decides three times before data is loaded | **Live** |
| [V3](docs/versions.md#v3-agentic-ai) | AI agents that help to clean files and answer harder questions, under the same human decisions | In development. It works only without AI so far, and isn't released |

[All versions](docs/versions.md) · [V3 roadmap](docs/v3/roadmap.md) · [Is V3 ready?](docs/v3/release-readiness.md)

## Help

- **Verity is slow to open:** it sleeps when nobody is using it, so give it about a minute.
- **You can't sign in:** ask your administrator for an account or a new password.
- **Your batch isn't moving:** cleaning and loading are started by hand for now, so it may wait a while.
- **You can't ask about a batch:** its data has to be approved and marked **Loaded** first.

The [user manual](docs/learn/user-manual/README.md) explains every step. Still stuck? [Open an issue](https://github.com/Suyog0-0/Verity/issues), but leave out passwords and personal data because issues are public.

---

<sub>Verity is not connected with Verisk. Building or running it yourself? See the [developer guide](docs/development.md) and the [project documentation](docs/learn/README.md).</sub>
