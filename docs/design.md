# Design: the audited page

How Verity looks, and why. The values themselves live in [`frontend/src/styles.css`](../frontend/src/styles.css); this page explains the decisions behind them.

## The idea

Verity's promise is that every row is accounted for. So the interface borrows from bookkeeping, not from dashboards:

- **The deep green field is where you act.** The page title, the next step and its button sit on it. The approval bar is green only while there is something to decide.
- **White is the record.** Entries are separated by ruled lines, not boxed in cards.
- **An account ends the way accounts do.** The review adds up to one large total with a single line above it and a double line below it.
- **Corrections stay visible.** The old value is struck through, and the new one is highlighted beside it.
- **The V is a tick.** One logo, in one size and one set of colours, always on the deep field: `app-brand`. The same tick marks a valid file.

## Rules

| Thing | Rule |
|---|---|
| Yellow | Look here: the main action on green, what a batch needs from you, a changed value. Not decoration. |
| Teal | Checked, or a link. |
| Red | Refused or failed. Always with a word or an icon, never colour alone. |
| Type | Mona Sans, wide and heavy for titles and totals, normal width for text. IBM Plex Mono for references, column names and code. |
| Numbers | Tabular figures, right-aligned in tables. |
| Corners and shadows | 4 to 6 px corners. Only dialogs have a shadow. |
| Details | Whatever isn't needed for the next decision (rules, fingerprints, finished files, history) starts closed. |
| Motion | Under 300 ms for controls. The mark draws itself once on the sign-in page. With reduced motion, movement is off. |
| Phones | Buttons are at least 44 px tall, and messages appear right after the form they belong to. Wide data tables scroll inside their own box. |

No gradients, glass, glows, pills or grids of identical cards.

## References

Studied in December 2026 for principles. No layout, text, image or code was copied. An award is listed only where the award's own site confirmed it.

| Site | Award | What stands out | What Verity uses | What it leaves out |
|---|---|---|---|---|
| [Pentagram Archive](https://www.pentagram.com/archive) | [Webby Winner 2026, Best User Experience](https://winners.webbyawards.com/2026/websites-and-mobile-sites/features-design/best-user-experience/363516/pentagram-archive) | An archive that stays calm with a lot in it | The record as the main thing on the page | Image grids: Verity has no images |
| [Affinity](https://www.affinity.studio) | [Webby People's Voice Winner 2026, Best Visual Design – Function](https://winners.webbyawards.com/winners/websites-and-mobile-sites/features-design/best-visual-design-function) | Few colours, used with confidence | One strong field colour and one accent | Large product pictures |
| [Dropbox Brand](https://brand.dropbox.com) | None confirmed | Ruled lines as the visible structure | Rules instead of cards | Playful motion |
| [Exat](https://exat.hottype.co) | None confirmed | Type large enough to be the picture | The total, and the sign-in headline | Type as decoration on working pages |
| [Stripe](https://stripe.com) | None checked | Headlines that are full statements | Answers written as a sentence | Gradients |
| [Linear](https://linear.app) | None checked | Dense, quiet, quick to read | The batch list on one line per batch | The dark theme |
| [Vercel](https://vercel.com) | None checked | Hard edges and strict alignment | Small corners, shared edges | Black and white only |
