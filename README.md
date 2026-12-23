<div align="center">

<img src="docs/assets/verity-hero.svg" width="100%" alt="Verity turns messy insurance data into information you can trust. AI proposes, Verity enforces, humans approve.">

<br>

**Verity checks and cleans insurance files, shows you what happened to every row,<br>and answers your questions about the data you approved.**

### [Open Verity →](https://verity-suyog.vercel.app)

[What you can do](#what-you-can-do) · [Getting started](#getting-started) · [User guide](#user-guide) · [Better questions](#asking-better-questions) · [Help](#help)

</div>

<br>

<img src="docs/assets/verity-batches.webp" width="100%" alt="The Batches page. Five sets of files are listed, each with its date, its customer, policy and claim files, its status and the next step.">

<p align="center"><sub>The Batches page: every set of files, where it stands, and what comes next.</sub></p>

## What you can do

**Bring your files together.** Upload customer, policy and claim files as one set, called a *batch*. Verity checks each file as it arrives.

**See what happened to every row.** Verity cleans a copy and never changes your uploads. Rows it can't fix safely are set aside with a reason, not deleted.

**Decide what counts.** Nothing is used for answers until a person has reviewed and approved it.

**Ask in plain English.** Type a question and get a short answer with a table and, where it helps, a chart.

## Getting started

1. Open **[verity-suyog.vercel.app](https://verity-suyog.vercel.app)** in your browser, on a computer or a phone.
2. Sign in with the email and password of the account your administrator created for you.
3. You arrive at **Batches**. Select a batch to see its files and results.
4. Select **Ask** at the top to ask a question about the data that has been loaded.

> [!NOTE]
> You need an account, and you can't create one yourself. The first visit after a quiet period can take about a minute, because Verity has to wake up.

> [!IMPORTANT]
> Verity is a learning project and all of its data is invented. Please don't upload real personal or insurance data.

---

## User guide

[1. Sign in](#1-sign-in) · [2. Find a batch](#2-find-a-batch) · [3. Review a batch](#3-review-a-batch) · [4. Add your own files](#4-add-your-own-files) · [5. Ask a question](#5-ask-a-question) · [6. Read charts and tables](#6-read-charts-and-tables)

### 1. Sign in

1. Enter your **Email** and **Password**. The eye button shows what you typed.
2. Select **Sign in**.

You see only your own batches and data. When you're finished, select **Sign out** at the top right.

### 2. Find a batch

The large heading on **Batches** tells you whether anything needs your attention. If something does, it's listed right below. Your batches follow, newest first.

- **Narrow the list** with **All**, **Needs attention**, **Collecting**, **Ready to finish** or **Finished**.
- **Search** by file name or by the first characters of the batch reference, such as `e8c5830d`.
- **Open a batch** by selecting its row.

The small tally mark on each row fills up as the batch moves through five steps: **Upload, Finish, Prepare, Review, Load**. The words on the right give the exact status:

| Status | What it means |
|---|---|
| **Collecting files** | Files are still missing. |
| **Waiting for a file** | A file is fine, but another file it depends on isn't there yet. |
| **File rejected** | A file has a problem. Open the batch to see why. |
| **Ready to finish** | Every file is valid. You can finish the batch. |
| **Finished** | The files are locked. Verity prepares a cleaned copy next. |
| **Awaiting review** | The cleaned copy is ready for a decision. |
| **Approved** | Someone approved it. Its rows aren't loaded yet. |
| **Loaded** | The clean rows are in use, and you can ask about them. |
| **Rejected** | A reviewer turned the result down. It won't be loaded. |
| **Stopped**, **Failed** or **Loading failed** | Something went wrong. Open the batch to see what. |

### 3. Review a batch

Open a batch that has been prepared and scroll to **What happened to every row**.

<img src="docs/assets/verity-review-summary.webp" width="100%" alt="What happened to every row. Of 17,631 rows received, 472 were set aside and 70 copies removed, which leaves 17,089 clean rows. Small marks draw the rows of each file.">

Read each line from left to right: rows **received**, minus rows **set aside**, minus exact **copies removed**, equals **clean** rows. The marks below draw the same numbers. Only clean rows are ever loaded.

Below that, **Why rows were set aside** counts the reasons, such as a missing value or an impossible one.

**To check individual rows:**

1. Go to **Before and after** and choose **Customers**, **Policies** or **Claims**.
2. Choose what to show: **All**, **Unchanged**, **Changed**, **Set aside** or **Copy removed**.
3. Compare the values. The original is crossed out and the new value is highlighted. The **Why** column explains the change.
4. Use **Previous** and **Next** to turn the pages.

<img src="docs/assets/verity-review-rows.webp" width="100%" alt="Before and after, showing changed claims. Dates such as Aug 16, 2022 are crossed out beside the new form 2022-08-16, with the reason at the end of each row.">

**To make the decision:** if your account is allowed to approve results, **Approve** and **Reject** appear at the bottom while a batch awaits review.

- **Approve**, then **Approve and load**, accepts the clean rows. You can add a note.
- **Reject** turns the result down. You have to say what's wrong with it.

> [!WARNING]
> A decision can't be changed afterwards, and a loaded batch can't be revised. Check the rows first.

### 4. Add your own files

1. On **Batches**, select **New batch**.
2. Tick the files it will contain, then select **Create batch**. Policies need customers, and claims need policies, either in the same batch or loaded earlier.
3. For each file, select **Choose a CSV file**. Each one can be up to 50 MB, and the page lists the columns it needs.
4. If a file is rejected, read the reason, correct the file and upload it again.
5. When every file is valid, select **Finish batch**, check the summary and select **Finish and lock files**.

To change files after that, open the batch and select **Revise batch**. This works until the batch is loaded.

> [!NOTE]
> Cleaning and loading don't start by themselves yet. Someone who runs Verity has to start them, so a batch can stay at **Finished** or **Approved** for a while.

### 5. Ask a question

1. Select **Ask** at the top.
2. Type your question, or select one under **Try one of these**.
3. Press **Enter** or select **Ask**.

While you wait, the page shows the step Verity is really on. It isn't a timed animation.

| Step | What's happening |
|---|---|
| **Write the query** | An AI model turns your question into a database search. It never sees your data. |
| **Check the query** | Verity makes sure the search can only read, never change anything. |
| **Check the plan** | Verity checks how much data the search would read. |
| **Run the query** | The search runs on your approved data. |

Most answers take a few seconds. Select **Stop** if you change your mind.

<img src="docs/assets/verity-ask-answer.webp" width="100%" alt="An answer to the question What share of claims is rejected in each region. The sentence names East as highest at 17.19% and West as lowest at 13.83%, above a bar chart and a table of five regions.">

The answer has these parts:

- **The headline** gives the result in one sentence, with the key numbers highlighted.
- **The text below it** says how your question was understood. Read it to make sure Verity answered what you meant.
- **The chart and table** hold the details.
- **Ask next** suggests related questions.

### 6. Read charts and tables

- **Bars compare groups**, such as regions. The longest bar is the highest value and has the darkest colour.
- **Lines show change over time**, such as claims per month. The highest and lowest points carry their numbers.
- **For one exact value**, point at the chart or tap it. On a keyboard, move to the chart and use the arrow keys.
- **The chart and the table show the same numbers.** The small coloured square in the table marks the column that is drawn. Other columns add detail.
- **No chart?** One result, or a list that wouldn't make a useful picture, is shown without one.
- **On a phone**, the table sits below the chart. If it's wider than your screen, swipe it sideways.

<div align="center">
<br>
<img src="docs/assets/verity-phone-batch.webp" width="38%" alt="A loaded batch on a phone, with the count of rows received, set aside, removed and clean.">
&nbsp;&nbsp;&nbsp;
<img src="docs/assets/verity-phone-ask.webp" width="38%" alt="The same Ask answer on a phone, with the bar chart below the sentence.">
<br>
<sub>A batch and an answer on a phone.</sub>
</div>

---

## Asking better questions

These are the examples Verity offers on the **Ask** page:

- *What is the average claim amount by age group?*
- *How many claims were made each month in 2025?*
- *Which policy type has the highest total premium?*
- *What share of claims is rejected in each region?*

**A good question says three things:** what to measure, how to group it, and which period or status you mean.

| Instead of | Try |
|---|---|
| Tell me about claims | How many claims are pending? |
| Which region is worst? | Which region has the highest share of rejected claims? |
| Show recent claims | How many claims were made each month in 2025? |

Verity answers only from loaded customers, policies and claims. It can't predict the future or explain why something happened. If the data can't answer, it says so instead of guessing.

## Help

<details>
<summary><b>I can't sign in</b></summary>
<br>

Check your email and password for typing mistakes. After too many attempts, wait a minute before you try again. There is no sign-up or password reset on the page, so ask your administrator if you need an account or a new password.

</details>

<details>
<summary><b>The page is slow or says Verity isn't responding</b></summary>
<br>

Verity rests when nobody is using it. Wait about a minute, then try again. If that doesn't help, check your internet connection.

</details>

<details>
<summary><b>I don't see any batches</b></summary>
<br>

You see only batches made with your own account, so a new account starts empty. If you expected some, select **All** and clear the search box.

</details>

<details>
<summary><b>My batch isn't moving</b></summary>
<br>

**Finished** and **Approved** batches wait until someone starts the next step. Your files are safe. If a file is missing or was rejected, the batch page says what to do.

</details>

<details>
<summary><b>I can't approve a result</b></summary>
<br>

Only people on the approval list can approve or reject. If the page says your account isn't on it, ask your administrator.

</details>

<details>
<summary><b>Ask is taking a long time</b></summary>
<br>

A busy AI model can need half a minute, and Verity may try another one. Keep the page open, or select **Stop** and ask again.

</details>

<details>
<summary><b>I got "No answer this time"</b></summary>
<br>

Read the message, then select **Try again**. If it happens again, ask something simpler and name what you want counted or averaged, and by what. You can ask up to 20 questions a minute.

</details>

<details>
<summary><b>It says "Not in the data"</b></summary>
<br>

The loaded data doesn't hold what you asked for. Ask about customers, policies or claims, and make sure the batch you have in mind is **Loaded**.

</details>

<details>
<summary><b>The answer isn't what I meant</b></summary>
<br>

Read the text below the headline to see how your question was understood. Then ask again, with the exact group, status or period you want.

</details>

Still stuck, or found a mistake? [Open an issue](https://github.com/Suyog0-0/Verity/issues). Issues are public, so never include passwords or personal data.

## About Verity

Verity is a learning project. It isn't an official Verisk product and has no connection with Verisk. Code contributions aren't open yet, and the project doesn't have a licence yet.

**For developers:** the [developer guide](docs/development.md) covers the architecture, local setup and tests. See also the [deployment guide](docs/deployment.md) and the [design notes](docs/design.md).

<sub>Screenshots taken on the live site on 23 December 2026. The data is invented, and the account's email address is hidden.</sub>
