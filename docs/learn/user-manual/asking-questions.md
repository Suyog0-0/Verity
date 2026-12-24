# Asking questions

> **Not released yet.** This page describes the code since 24 December 2026. Until the next release, the live website still asks Google Gemini to write the query.

You can ask about batches that are **Loaded**. Verity can't see any other data.

## Ask a question

1. Select **Ask** at the top.
2. Type your question, or select one under **Try one of these**.
3. Press **Enter** or select **Ask**.

These four examples are on the page:

- *What is the average claim amount by age group?*
- *How many claims were made each month in 2025?*
- *Which policy type has the highest total premium?*
- *What share of claims is rejected in each region?*

## Leave out personal details

Verity reads your question with its own rules. It isn't sent to an AI model or to any other company.

Still, answers are about groups, not about single people. If your question holds an id, a contact detail or an exact day, you see **Please change the question**.

| Instead of | Try |
|---|---|
| What did customer 42 claim? | What is the average claim in the North? |
| How many claims were made on 14 March 2025? | How many claims were made in March 2025? |

**Verity can't recognise every name.** West is a region and also a surname, so *premium for West* is answered for the region.

## If Verity asks back

Some questions can mean more than one thing. Then you see **Which do you mean?** and up to four choices. Nothing has been worked out yet. Select the one you mean, or change your question.

*Average premium in 2024*, for example, could be about policies that started, ended or were active in 2024.

## While you wait

The page shows the step Verity is really working on:

| Step | What it means |
|---|---|
| **Understand the question** | Verity's own rules read your question |
| **Prepare a safe query** | Verity builds a search that can only read |
| **Check the plan** | Verity makes sure the search isn't too large |
| **Run the query** | The search looks through your approved data |

Most answers take a moment. Select **Stop** if you change your mind.

## Read the answer

<img src="../../assets/verity-ask-answer.webp" width="100%" alt="The answer says that East has the highest share of rejected claims at 17.19% and West the lowest at 13.83%, above a bar chart and a table of five regions.">

*The answer to "What share of claims is rejected in each region?"*

1. **The large sentence** is the result. The most important numbers are highlighted.
2. **The text below it** says how your question was understood. Check that it matches what you meant.
3. **The chart and the table** show the details. See [Charts and tables](charts-and-tables.md).
4. **Ask next** suggests more questions.

**The query that was run** is for people who want to check the search itself. You can leave it closed.

## Ask better questions

A good question says **what** to measure, **how** to group it, and **which** period or status you mean.

| Instead of | Try |
|---|---|
| Tell me about claims | How many claims are pending? |
| Which region is worst? | Which region has the highest share of rejected claims? |
| Show recent claims | How many claims were made each month in 2025? |

Ask for one number at a time, and for groups rather than a list of customers or claims.

Verity knows a limited set of words. If it doesn't understand one, it says **No answer to that**, tells you which word it was, and shows questions that work. It doesn't guess. It also can't predict the future or explain why something happened.

**About premiums:** a premium is the agreed price of a policy for one year. Your data doesn't say whether it was paid, so Verity can't tell you what was collected.

Answers aren't saved. Copy anything you want to keep before you leave the page.

**Next:** [Charts and tables](charts-and-tables.md)
