# Reviewing a batch

When a cleaned copy is ready, the batch says **Awaiting review**. Here you check what Verity did and decide whether the clean rows may be used.

## 1. See what happened to every row

Open the batch and go to **What happened to every row**.

<img src="../../assets/verity-review-summary.webp" width="100%" alt="Of 17,631 rows received, 858 were set aside and 70 copies were removed, which leaves 16,703 clean rows.">

*Read each line from left to right: received, minus set aside, minus copies removed, equals clean.*

| Word | Meaning |
|---|---|
| **Received** | Rows in your file |
| **Set aside** | Rows Verity couldn't fix safely. They keep their original values and are never used |
| **Copies removed** | Rows that were exactly the same as another one |
| **Clean** | Rows that are ready to be used |

**Why rows were set aside** lists the reasons, such as a missing value or an impossible one.

## 2. Look at single rows

1. Go to **Before and after** and select **Customers**, **Policies** or **Claims**.
2. Choose what to see: **All**, **Unchanged**, **Changed**, **Set aside** or **Copy removed**.
3. Compare the values. The original is crossed out, and the new one is highlighted.
4. Read **Why** at the end of the row.
5. Use **Previous** and **Next** for more rows, or type a page number and press Enter.

<img src="../../assets/verity-review-rows.webp" width="100%" alt="Page 1 of 4 of the changed customers. A region such as Western is crossed out beside West, with the reason at the end of the row. Previous, a page number and Next are above the table.">

*Regions and dates written in different ways now all look the same. The reason says which answer or rule each change comes from.*

## 3. Make the decision

You see **Approve** and **Reject** only if your account is allowed to decide.

**To approve:** select **Approve**, add a note if you like, then select **Approve and load**.

**To reject:** select **Reject**, write what's wrong, then select **Reject result**. You can correct the files afterwards with **Revise batch**.

> [!WARNING]
> You can't change a decision later, and a loaded batch can't be changed. Look at the rows first.

## After approving

The batch says **Approved**, then **Loading**, then **Loaded**. Either all clean rows are saved or none are. If the batch says **Loading failed**, read the reason and select **Try the load again**.

On a phone, the same page is arranged from top to bottom:

<p align="center"><img src="../../assets/verity-phone-batch.webp" width="40%" alt="A loaded batch on a phone, with its eight steps done and the rows received, set aside, removed and clean."></p>

*A loaded batch on a phone.*

**Next:** [Asking questions](asking-questions.md)
