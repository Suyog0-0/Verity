# Design: the audited page

How Verity looks, and why. The values themselves live in [`frontend/src/styles.css`](../frontend/src/styles.css); this page explains the decisions behind them.

## The idea

Verity's promise is that every row is accounted for. So the interface borrows from bookkeeping, not from dashboards:

- **Every row is drawn.** The tally (`app-tally`) turns a batch's real totals into marks: upright for clean, struck for set aside, short for a removed copy. One mark stands for a round number of rows, written beside it, and an exception never rounds away to nothing. On the sign-in page the same picture is an illustration, with no numbers beside it.
- **The title says what to do.** The list opens with how many batches need attention and links to the first three. A batch is titled with its next step, and its reference is a detail above it.
- **The deep green field is where you act.** The page title, the next step and its button sit on it. The approval bar is green only while there is something to decide.
- **White is the record.** Entries are separated by ruled lines, not boxed in cards.
- **An account ends the way accounts do.** The review adds up to one large total with a single line above it and a double line below it.
- **Corrections stay visible.** The old value is struck through, and the new one is highlighted beside it.
- **The V is a tick.** One logo, in one size and one set of colours, always on the deep field: `app-brand`. The same tick marks a valid file.

## Rules

| Thing | Rule |
|---|---|
| Yellow | Look here: the main action on green, a batch that needs attention, a changed value. Not every open batch, or it stops meaning anything. |
| Teal | Checked, or a link. |
| Red | Refused or failed. Always with a word or an icon, never colour alone. |
| Type | Mona Sans, wide and heavy for titles and totals, normal width for text. IBM Plex Mono for references, column names and code. |
| Numbers | Tabular figures, right-aligned in tables. |
| Corners and shadows | 4 to 6 px corners. Only dialogs have a shadow. |
| Details | Whatever isn't needed for the next decision (rules, fingerprints, finished files, history) starts closed. |
| Motion | Under 300 ms for controls. The tally draws itself once, in 900 ms. With reduced motion, movement is off. |
| Phones | Buttons are at least 44 px tall, and messages appear right after the form they belong to. Wide data tables scroll inside their own box. |

No gradients, glass, glows, pills or grids of identical cards.

## References

Studied in December 2026 for principles. No layout, text, image or code was copied. An award is listed only where the award's own site confirmed it.

| Site | Award | What stands out | What Verity uses | What it leaves out |
|---|---|---|---|---|
| [Pentagram Archive](https://www.pentagram.com/archive) | [Webby Winner 2026, Best User Experience](https://winners.webbyawards.com/2026/websites-and-mobile-sites/features-design/best-user-experience/363516/pentagram-archive) | An archive that stays calm with a lot in it | The record as the main thing on the page | Image grids: Verity has no images |
| [Affinity](https://www.affinity.studio) | [Webby People's Voice Winner 2026, Best Visual Design – Function](https://winners.webbyawards.com/winners/websites-and-mobile-sites/features-design/best-visual-design-function) | Few colours, used with confidence | One strong field colour and one accent | Large product pictures |
| [Google Store](https://store.google.com) | [Webby People's Voice Winner 2026, Best User Interface](https://winners.webbyawards.com/winners/websites-and-mobile-sites/features-design/best-user-interface) | One clear next action for each item | The next step as the link itself | Product photos, rounded panels |
| [Lando Norris](https://landonorris.com) | [Awwwards Site of the Year](https://www.awwwards.com/annual-awards/winners) | One graphic idea carried through every page | The tally on sign-in and in the review | Heavy scroll effects, mixed typefaces |
| [Dropbox Brand](https://brand.dropbox.com) | None confirmed | Ruled lines as the visible structure | Rules instead of cards | Playful motion |
| [Exat](https://exat.hottype.co) | None confirmed | Type large enough to be the picture | The total, and the sign-in headline | Type as decoration on working pages |
| [Stripe](https://stripe.com) | None checked | Headlines that are full statements | Answers written as a sentence | Gradients |
| [Linear](https://linear.app) | None checked | Dense, quiet, quick to read | The batch list on one line per batch | The dark theme |
| [Vercel](https://vercel.com) | None checked | Hard edges and strict alignment | Small corners, shared edges | Black and white only |
