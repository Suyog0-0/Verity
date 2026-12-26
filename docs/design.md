# Design: the turning field

How Verity looks, and why. The values themselves live in [`frontend/src/styles.css`](../frontend/src/styles.css); this page explains the decisions behind them.

## The idea

Verity's promise is that every row is accounted for, and its work is a handover: a person does something, then Verity does something, then the person decides. So the interface shows two things before anything else: **whose turn it is**, and **how far the batch has come**.

- **The field turns.** The top of every page is one strong colour, and the colour is the situation. Yellow: your turn. Deep green: Verity's turn, or nothing to do. Red: something stopped. Teal: done. No colour: ended by a person. Everything on a field takes its colours from it, so a part of the page never has to know which field it is on.
- **Five steps, five strokes.** A batch is uploaded, finished, prepared, reviewed and loaded. That is one tally gate (`app-gate`): solid strokes are done, an outline is where it is now, pale strokes are still to come, and the fifth crosses the rest once the rows are loaded. It is the same mark in the list and on the batch's own page, where it grows out of the row that was opened.
- **Eight steps under the gate, in words.** Every batch page has one line of steps (`app-path`): Upload, Questions, Plan, Cleaning, Result, Checks, Review and Loading. Each says how it stands and, where it hasn't started, who acts: you or Verity. Under it is what happens next. It is worked out from what the API recorded (`pathOf` in `ingest/path.ts`), so an older batch says "Not part of this batch" where it never had a step, and a reopened, held or stopped batch says so. On a small screen it is one line: "Step 3 of 8: Plan".
- **Every row is a mark.** The review draws a file's real totals (`app-tally`): clean rows stand in line, rows set aside drop below it, and removed copies are cut short. One mark stands for a round number of rows, written above them, and an exception never rounds away to nothing. On the sign-in page the same picture is an illustration, with no numbers beside it.
- **The title says what to do, the line under it says why, and the button does it.** The batch's reference is a detail above them.
- **White is the record.** Entries are separated by ruled lines, not boxed in cards.
- **An account ends the way accounts do.** The review adds up to one very large total over a double line.
- **Corrections and answers are marked by hand.** An old value is struck through with the new one highlighted beside it, and the numbers an answer turns on are highlighted in its sentence.
- **The V is a tick.** One logo, in one size and one set of colours, always on deep green: `app-brand`.
- **Verity working is the V being written.** While something runs, the logo's own two strokes are drawn, short one first (`app-mark`). When it's over, the stroke being drawn is finished and what stands there is the logo itself. On Ask it is drawn on the green field, and the field turns white with the answer.
- **Progress is only what happened.** The four stages of a question (`.stages`) move when the API says so. There is no percentage and no guessed step. A stage that never began says "Not reached". [Every waiting state](loading.md) has its own page.

## Rules

| Thing | Rule |
|---|---|
| Fields | One per page, plus the decision bar and the head of a dialog, which are yellow because they wait for a person. The header stays deep green. |
| Yellow on white | Only a highlight: a changed value, a key number. |
| Teal on white | Checked, or a link. |
| Red on white | Refused, failed or set aside. Always with a word, a shape or an icon, never colour alone. |
| Type | Mona Sans. Narrow and heavy for titles, totals and questions, so letters stand like strokes. Normal width for text. Wide only in the logo. IBM Plex Mono for references, column names and code. |
| Type sizes | Only the steps in `styles.css`: 13 px for labels and notes, 15 for text, 16 to 19 for names, 22 to 34 for headings, up to 40 for an answer, 60 for a single number and 68 for a page title. |
| Numbers | Tabular figures, right-aligned in tables. The API sets how many decimals a column gets, so the sentence, the chart and the table write the same number the same way. |
| Charts | One series, so the title names it and there is no legend. Bars carry their name and value above them; a line names its highest and lowest point. A teal square marks the drawn column in the table. Reachable with the arrow keys. |
| Corners and shadows | 2 px corners. Only dialogs have a shadow. |
| Buttons | One solid button per field, for what the title asks. Other ways on are outlined or underlined. |
| Details | Whatever isn't needed for the next decision (rules, fingerprints, finished files, history) starts closed, after the decision. |
| Decisions | One dialog for all of them (`app-decision`). Nothing is chosen in advance. A reason that is needed is asked for in words when the field is left empty, and what was written is kept if the dialog is closed. |
| Fields | What is wrong is said beside the field in words, when it is left or sent, never while someone is still typing. The API checks everything again. |
| Emails | The same colours and the same order: whose turn it is, what happened, the facts, what to do next and one button. Tables and inline styles only, no images and no web fonts (`worker/verity_worker/emails.py`). |
| Motion | It explains something or it isn't there: the gate growing from its row, its strokes being drawn, the tally filling. Each runs once, in under a second. Only the V repeats, for as long as the work really takes. Controls take under 300 ms. With reduced motion, movement is off. |
| Phones | Buttons are at least 44 px tall. Rows of data become short notes, with what changed first. Other wide tables scroll inside their own box. |

No gradients as decoration, glass, glows, pills or grids of identical cards.

## References

Studied in December 2026 for principles. No layout, text, image or code was copied. An award is listed only where the award's own site confirmed it.

| Site | Award | What stands out | What Verity uses | What it leaves out |
|---|---|---|---|---|
| [Pentagram Archive](https://www.pentagram.com/archive) | [Webby Winner 2026, Best User Experience](https://winners.webbyawards.com/winners/websites-and-mobile-sites/features-design/best-user-experience) | An archive that stays calm with a lot in it | The record as the main thing on the page | Image grids: Verity has no images |
| [Affinity](https://www.affinity.studio) | [Webby People's Voice Winner 2026, Best Visual Design – Function](https://winners.webbyawards.com/winners/websites-and-mobile-sites/features-design/best-visual-design-function) | Few colours, used with confidence | Whole fields of colour, each with one meaning | Large product pictures |
| [Google Store](https://store.google.com) | [Webby People's Voice Winner 2026, Best User Interface](https://winners.webbyawards.com/winners/websites-and-mobile-sites/features-design/best-user-interface) | One clear next action for each item | The next step as the title and the button | Product photos, rounded panels |
| [Lando Norris](https://landonorris.com) | [Awwwards Site of the Year](https://www.awwwards.com/annual-awards/winners) | One graphic idea carried through every page | The tally in the list, the batch, the review and sign-in | Heavy scroll effects, mixed typefaces |
| [Exat](https://exat.hottype.co) | None confirmed | One field of colour, with type as the picture | The titles, the total and the sign-in poster | Type as decoration on working pages |
| [Dropbox Brand](https://brand.dropbox.com) | None confirmed | Ruled lines as the visible structure | Rules instead of cards | Playful motion |
| [Linear](https://linear.app) | None checked | Dense, quiet, quick to read | The batch list on one line per batch | The dark theme |
| [Stripe](https://stripe.com) | None checked | Headlines that are full statements | Answers written as a sentence | Gradients |
| [Vercel](https://vercel.com) | None checked | Hard edges and strict alignment | Small corners, shared edges | Black and white only |
