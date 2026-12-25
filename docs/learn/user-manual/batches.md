# Batches

A batch is a set of files that belong together: customers, policies and claims.

## Find a batch

1. Select **Batches** at the top.
2. Read the large heading. It tells you whether anything needs your attention, and lists it below.
3. Use the buttons above the list to see fewer batches: **All**, **Needs attention**, **Collecting**, **Ready to finish** or **Finished**.
4. Or type in **Search**. You can use part of a file name, or the first characters of the batch's reference.
5. Select a row to open the batch.

## What the status means

The small tally mark fills up as a batch goes through five steps: **Upload, Finish, Prepare, Review, Load**. The words beside it are more exact:

| Status | What it means | What you can do |
|---|---|---|
| **Collecting files** | Files are still missing | Upload them |
| **Waiting for a file** | A file is fine, but another one it needs isn't there yet | Upload the other file |
| **File rejected** | A file has a problem | Open the batch and read the reason |
| **Ready to finish** | Every file is fine | Select **Finish batch** |
| **Finished** | The files are locked, and a cleaned copy comes next | Wait |
| **Waiting to start**, **In progress** | The cleaned copy is waiting its turn or being made | Wait |
| **Questions for you** | Verity found values that only you can explain | [Answer them](cleaning-plan.md#answer-the-questions) |
| **Plan to approve** | Verity wrote down what it would change | [Read and approve it](cleaning-plan.md#approve-the-plan) |
| **Plan rejected** | Someone turned the plan down | Correct the files with **Revise batch** |
| **Awaiting review** | The cleaned copy is ready | [Review it](reviewing-a-batch.md) |
| **Approved**, **Loading** | The clean rows are about to be saved for use | Wait |
| **Loaded** | The clean rows are in use | [Ask about them](asking-questions.md) |
| **Rejected** | Someone turned the result down | Correct the files with **Revise batch** |
| **Stopped**, **Failed**, **Loading failed** | Something went wrong | Open the batch and read why |

> [!NOTE]
> Cleaning and loading are started by hand by the person who runs Verity. A batch can stay at **Finished** or **Approved** for a while. Your files are safe.

## Add your own files

1. On **Batches**, select **New batch**.
2. Tick the files it will contain, then select **Create batch**. A policy file needs a customer file, and a claim file needs a policy file.
3. For each file, select **Choose a file**, or drop the file there. It can be a CSV or [another text file](../phase-5-text-files.md), up to 50 MB. The page lists the columns it needs.
4. Wait until each file says **Valid**. If one is rejected, read the reason, correct the file and upload it again.
5. Select **Finish batch**, check the summary, then select **Finish and lock files**.

You can save a spreadsheet as a CSV file in Excel, Numbers or Google Sheets.

## Change files after finishing

1. Open the batch and select **Revise batch**.
2. Select **Start revision 2** (the number goes up each time).
3. Replace the files you want to change, then finish the batch again.

This works until the batch is loaded. After that it can't be changed.

**Next:** [Questions and the cleaning plan](cleaning-plan.md)
