# Phase 7: Deployment and finishing touches

> **In simple words:** We put Verity on the internet, made it easier to use, faster and safer, and wrote its guides. Cleaning, loading and emails still have to be started by hand.

| | |
|---|---|
| **Status** | Partially completed. The website and API are live, the workers aren't hosted |
| **Built** | 22 and 23 December 2026, from commit `280fd03` on, side by side with [Phase 6](phase-6.md) |

## Goals and requirements

**Goals**

- Put Verity online at no cost.
- Give it a design of its own that a person understands without training.
- Find and close security gaps, and shorten waiting times.
- Finish the README, the guides and the project documentation.

**Requirements**

- No secret in the repository, a log or the browser.
- Every release needs the owner's approval. A push deploys no new code.
- Progress on screen must be real, never a timed animation.
- Usable with a keyboard, on a phone and with reduced motion.

## Architecture at a glance

| Topic | In this phase |
|---|---|
| Design decisions | Website and API on separate free hosts. One Supabase project for development and the live site. Workers stay manual |
| APIs and integrations | Vercel and Render. [`POST /api/ask/stream`](technical/api.md#ask) for live progress |
| Database changes | None |

The [deployment guide](../deployment.md) has a diagram of the hosts and the steps for a release.

## How it was built

| Work | What changed | Commits |
|---|---|---|
| Hosting | Website on Vercel, API in a container on Render. The API answers only the website's own address | `280fd03`, `738af54` |
| Design | First the app was redrawn as an audited page. Then came the tally, where every mark stands for rows. In the current design, each page's colour shows whose turn it is | `7e4d3ce`, `c65a6f9`, `8de0e3a` |
| Security review | Closed gaps in the SQL checker, limited the size of answers and CSV rows, added a full content security policy | `58b51ab` |
| Speed | Faster file reading, reviews opened with fewer waits, API compiled ahead of time, files kept in the browser | `0da07c0` |
| Reliability | Fewer database connections for each copy of the API, so two copies fit during a release | `22355bb` |
| First impression | A loading screen that works before any script, and one logo everywhere | `d989853`, `e624afd` |
| Ask | Real progress step by step, new charts, one number format for sentence, chart and table | `17f8951`, `acad089`, `d00a6e2` |
| Documentation | README for users, developer guide, and this set of guides | `e4ca242`, `092c849`, and the closeout |

### Decisions worth knowing

| Decision | Why |
|---|---|
| The API sends progress, and the website never guesses it | A step that moves on a timer would be a lie |
| At most 5 and 2 database connections for each API copy | A release runs two copies, and the logins allow 15 and 5 |
| Release the API before the website | The older website works with the newer API, but not the other way round |
| The reasons behind the design are written down | See the [design notes](../design.md) |

### What the original brief asked for

| Asked for | Result |
|---|---|
| Design polish and error handling | Done |
| Final README with screenshots | Done |
| A demo script | Not done. There is none in the repository |
| Running the workers without a person | Not done. GitHub Actions is only an idea so far |
| Dark mode | Not built. The current design uses fields of colour with one meaning each |

## Testing and validation

- The automated tests of all parts were extended with each change. The latest results are in the [verification record](phase-summary.md#verification-record).
- After the release on 23 December 2026, sign-in, batches, review and Ask were checked on the live site. One question met an overloaded model, and the next model answered it.
- The live site and API answered again during this closeout, and the API refused requests without a token.

## Outcome

Verity can be opened by anyone with an account, at [verity-suyog.vercel.app](https://verity-suyog.vercel.app). Uploading, finishing, reviewing, approving and asking work there. Preparing, loading and emails wait for a person to start them.

## Known limitations

- The workers aren't hosted or scheduled.
- The API sleeps after 15 minutes without visitors, and the next request waits about a minute.
- Development and the live site share one database.
- No upload has been tested on the live site since the stricter content security policy, because that would write to the live data.
- Going back to an earlier release has never been practised.
- `.github/workflows/` is empty, so tests run only when someone starts them.

## Related

[Phase summary](phase-summary.md) · [Deployment guide](../deployment.md) · [Design notes](../design.md) · [User manual](user-manual/README.md) · Previous: [Phase 6](phase-6.md)
