# Waiting: what Verity shows, and why

Every place in the website where somebody has to wait, what they see there, and how the wait was made shorter. The look itself is in the [design notes](design.md).

## Rules

- **Shorten the wait first.** What is already known is shown at once. What will be needed next is asked for at the same time.
- **Say only what is known.** A message names what is really going on. There is no invented percentage, stage or minimum duration.
- **Grey shapes have the shape of what is coming,** so nothing jumps. They show after 0.15 seconds, because a shorter wait needs no picture. The data itself is never held back.
- **A button keeps its size** and says what it is doing. A second press does nothing.
- **Old data is marked as old.** If a check fails, what was there stays, with a note that it may be out of date.
- **Reading may be tried again freely. Changes are never repeated by themselves,** because a missing answer doesn't prove that nothing was saved.

## Every waiting state

| Location | Operation | What shows | Message | Progress | Can be cancelled |
|---|---|---|---|---|---|
| First opening | The website's own code | The V being written | Getting Verity ready… After 8 seconds: This is taking longer than usual. Your connection may be slow. | None | Reload, or Try again after 8 seconds |
| First opening, session about to end | Renewing the session | The V being written | Checking your session… After 8 seconds, that the server may have to wake up | None | Reload |
| Any page | Any request without an answer for 8 seconds | Note at the lower left | This is taking longer than usual. The server sleeps when nobody uses it, and waking it can take a minute. If it answered in the last 10 minutes: Verity is still waiting for its server. | None | Leaving the page stops what it was reading |
| Moving between pages | The page's code, usually already here | The V in the header | None | None | Choose another page |
| Sign in | Checking the password | Button | Signing in… After 8 seconds, that the server may have to wake up | None | No |
| Sign out | Ending the session, 5 seconds at most | Button with a spinner | Signing out…, for screen readers | None | No |
| Batches, first time | Reading the list | Grey rows, as many urgent ones as last time | Loading your batches…, for screen readers | None | Leave the page |
| Batches, again | Reading the list again | The last list, which can be used | Checking for changes…, after 0.4 seconds | None | Leave the page |
| New batch | Creating it | Button | Creating… | None | No |
| Batch | Reading the batch | Its reference, and grey shapes. Coming from the list also its colour and its steps | Loading the batch…, for screen readers | None | Leave the page |
| Batch, files | Reading the chosen file | Text at the file | Reading the file. | None | Leave the page |
| Batch, files | Uploading | Bar | Uploading. Keep this page open. | Real percentage of bytes sent | Leave the page, after a question |
| Batch, files | The server's check | Text at the file | Uploaded. Checking its contents and columns. | None | No |
| Batch, Leave out or Add | Saving which files the batch needs | The file changes at once. If the server refuses, it goes back and says why in the same row | This didn’t change. And the server’s reason | None | No |
| Batch, Finish | Locking the files | Button | Locking files… | None | No |
| Batch, Revise | Opening a new revision | Button | Reopening… | None | No |
| Batch, preparation | Reading how far it is | Grey lines | Reading how far the preparation is…, for screen readers | None | Leave the page |
| Batch, preparation running | A worker's five steps, asked for again every few seconds | List of steps | Each step: Done, In progress, Not started or Stopped | Real steps, recorded by the worker | Revise batch |
| Review | Reading the decisions | Totals at once, grey lines below | Loading review…, for screen readers | None | Leave the page |
| Result or review, rows | Comparing the rows with the original file | A grey table, as tall as the real one | Comparing the rows with the original file…, for screen readers | None | Leave the page |
| Result or review, next rows | The next page or another kind | The rows before, paler. A page that was seen, or asked for ahead, is there at once | Getting these rows… | None | Choose something else |
| Review, decision | Saving the decision | Button | Saving… | None | No |
| Review, load again | Asking for another try | Button | Asking for it… | None | No |
| Review, loading | The load itself, asked for again every few seconds | Status | Approved, then Loading, then Loaded or Loading failed | Real status | No |
| Ask, sent | The question is on its way | The V being written, four stages | Sending your question | Seconds since it was sent | Stop |
| Ask, reading | Fixed rules read the question | Stage marked Now | Understanding the question | Real stage, seconds | Stop |
| Ask, checks | The query is built, then its plan is checked | Stage marked Now | Preparing a safe query, then Checking the plan | Real stage, seconds | Stop |
| Ask, database | The query runs | Stage marked Now | Running the query | Real stage, seconds | Stop |
| Ask, silence | No new event for 45 seconds | Note at the stage | Nothing new has arrived for a while, so the connection may be lost. You can stop and ask again. | Seconds | Stop |
| Ask, chart | The chart's code, if it isn't here yet | Grey field as tall as the chart. Sentence and table are already there | Drawing the chart… | None | No need |

The sentence, chart and table of an answer are built right after the query has run, so that isn't shown as a stage of its own. While Ask works, the page never shows the query.

## What the page keeps, and what it never guesses

- **Rows that were compared stay with the page.** The rows of one result can never change, because a result is stored once and known by its fingerprint. Another version gets a new, empty table. Pointing at Next, or turning a page, asks for the one after it. Leaving the page forgets all of them.
- **The API keeps small compared results for 10 minutes,** for files of up to 4 MB together, so a page doesn't read three files from Storage again. Who may see them is still asked of the database every time. Larger files are read each time, as before.
- **Only one thing shows before the server has confirmed it:** leaving a file out of an open batch, which can be undone. Finishing, reopening, approving, rejecting, loading and sending an email always wait for the answer.

## When it goes wrong

| What happened | What people see | What they can do |
|---|---|---|
| Nothing there yet | What a batch is, and how to start | New batch |
| No connection | You're offline. Connect to the internet and try again. | Try again |
| No answer for 150 seconds, only when reading | Verity isn't responding | Try again |
| A page's first request fails | What didn't load, and the server's reason | Try again |
| A later check fails | The last data, marked as possibly out of date | Nothing: running work is checked again every few seconds. The list has Try again |
| A change gets no answer | The reason, and the button is back | Look at the batch, then decide |
| The connection breaks during a question | The connection was lost before the answer arrived. Check it, then ask again. | Try again. The question is still there |
| Stopped by the person | Stopped. Your question is still here. | Ask |
| Session ended | The sign-in page, which says so | Sign in |
| A page's code is gone after a release | The page is loaded again from the server, then opens | Nothing |

## For developers

| Piece | What it does |
|---|---|
| [`ui/doing.ts`](../frontend/src/app/ui/doing.ts) | A button's label and what it says while it works, in the same space |
| [`core/late.ts`](../frontend/src/app/core/late.ts) | Notices any request that takes longer than 8 seconds |
| `.skeleton` in [`styles.css`](../frontend/src/styles.css) | The grey shapes |
| `read` in [`batch-api.ts`](../frontend/src/app/ingest/batch-api.ts) | Stops a request when the part of the page that asked for it is gone |
| `kept` in the same file | The last list. Only in memory, only for the same person, and dropped after every change made here |
| [`boot.ts`](../frontend/src/app/boot.ts) | The first screen, which works before any of the app's code |

- **For screen readers,** waiting is announced in `role="status"` and failures in `role="alert"`. The seconds on Ask aren't read out, and rows that are being replaced are `aria-busy`. Only the upload is a real progress bar.
- **With reduced motion** nothing breathes, grows or fades. Words and shapes stay.
- **An open session** is used as it is while it lasts at least 90 more seconds. The server checks it at every request, so this only saves a trip.

## Measured

On one MacBook, 23 December 2026, with invented data and a stand-in API that answers after 250 milliseconds. Medians of three runs, in seconds. The phone is simulated: 1.6 Mbit/s, 150 ms delay and a processor four times slower.

| What | Laptop before | Laptop now | Phone before | Phone now |
|---|---|---|---|---|
| Batches: page visible | 0.32 | 0.07 | 2.08 | 1.51 |
| Batches: list there | 0.60 | 0.35 | 2.21 | 1.80 |
| Review opened by its address: batch there | 0.60 | 0.34 | 2.55 | 2.05 |
| Review opened by its address: rows there | 1.39 | 1.13 | 3.42 | 3.05 |
| Review opened from the list: rows there | 0.94 | 0.66 | 1.64 | 0.92 |
| Batch opened from the list: batch there | 0.81 | 0.38 | 0.85 | 0.90 |
| Back to the list | 0.29 | 0.03 | 0.80 | 0.10 |
| Ask page ready | 0.32 | 0.08 | 2.06 | 1.55 |
| After signing in: list there | 0.80 | 0.79 | 1.30 | 0.80 |
| Session had ended: list there | 0.84 | 0.84 | 2.84 | 2.35 |

The code needed before the first page fell from 122 to 103 kB compressed. All the code together grew by 15 kB before compression, 1.5 percent. The wait for the batch itself on a phone didn't get shorter, because the whole page now arrives together with its rows. These are not measurements of the live site.

### Before and after, the comparison table

On one MacBook, 26 December 2026, with an invented batch of 17,631 rows and a storage that answers after 80 milliseconds. Medians of three runs. "Before" is `12ee7ca` and "now" is `8d4086d`, each with its own API and website.

| What | Before | Now |
|---|---|---|
| Page opened by its address: rows there | 339 ms | 158 ms |
| The same, for the first person after the API started | 840 ms | 846 ms |
| Another filter, such as **Changed** | 131 ms | 36 ms |
| **Next** | 113 ms | 38 ms |
| **Previous** | 127 ms | 39 ms |
| Files read from storage for each press | 3 | 0 |
| Processor time of the API for the whole test | 3.5 s | 2.1 s |
| Sent to the browser on opening | 34 kB | 34 kB |

The API keeps a compared result of at most 4 MB until nobody has looked at it for ten minutes, and asks the database who is asking every time. The browser fetches the next page early. So the very first look is as slow as before, and everything after it is faster. The table never holds more than 50 rows, so it needs no virtual scrolling. A page further on is opened by its number (`d119be1`): the last of 101 pages was there in less than 50 ms.
