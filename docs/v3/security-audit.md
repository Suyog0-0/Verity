# Security audit

Done on 30 December 2026, on `v3-dev` at `4a810a2` and on the live website and API, which run V2. **No critical or high finding.** Four medium ones are open, and three of them need the owner.

It was done by the same author as the code, with reading, tests and a few harmless requests. It isn't a penetration test by somebody else, and it doesn't promise that nothing was missed.

## Findings

| # | Finding | Severity | What could happen | What to do | State |
|---|---|---|---|---|---|
| 1 | **`main` and `v3-dev` have no protection on GitHub** | Medium | A wrong or stolen push replaces the code without any check | Protect both: no force push, and every check must pass | Owner's setting |
| 2 | **Nobody is told about new holes in packages.** GitHub's alerts are off | Medium | A hole that becomes known tomorrow stays unnoticed. Today there is none | Turn on Dependabot alerts, which are free | Owner's setting |
| 3 | **A personal column with a harmless name can reach an AI** as a reading of its values ([privacy](privacy.md)) | Medium, once a provider is connected | A detail about a person leaves Verity | Invented data only, until the owner has decided about real data | **Smaller since 30 December 2026:** initials that stand beside other initials stay here, since 31 December also `J. S.` and `R-F`. The rest can't be seen in a file, so it is the owner's decision |
| 4 | **The preparation worker controls Docker** ([`compose.yaml`](../../worker/compose.yaml)) | Medium, only if it is hosted | Whoever takes over this worker controls its server | It runs only on the owner's computer. Before hosting, give it a server of its own | Known and accepted |
| 5 | Only Ask had a limit on requests per minute | Low | A signed-in person could slow the API down for others | Every person has 300 requests a minute for everything together, and Ask keeps its 20 questions | Fixed on 30 December 2026 in `v3-dev`, not in the live V2 |
| 6 | The API's storage key opens every stored file | Low | A mistake in the API could show somebody else's file. The database rules don't cover storage | Keep all file paths inside the API, as now | Accepted |
| 7 | A copied sign-in token works until it runs out, also after signing out | Low | Somebody with the token has access for that time | Usual for this kind of sign-in | Accepted |
| 8 | No test proved that every endpoint needs a sign-in | Low | A new endpoint could be left open by mistake | A test now lists all endpoints. It failed when one was opened on purpose | **Fixed** |
| 9 | Container images are named by version, not by fingerprint | Low | A changed image of the same version would be used | Name the fingerprint when the workers are hosted | Open |
| 10 | On the hosted website a person could not have taken back a yes to AI. The API didn't let a website at another address use `DELETE` | Medium, once a provider is connected | Verity would go on sending what somebody no longer allows | The rule now names every method the API has, and a test compares the two | **Fixed** on 30 December 2026, before anybody could allow anything. V2 isn't affected |

## What was checked

| Area | How | Result |
|---|---|---|
| **Sign-in** | Code, and tests with wrong, expired and foreign tokens | Signature, issuer, audience, role and time are checked. New sign-ups are off on the live project |
| **The live site as a stranger** | Nine requests to the API, four to Supabase, one to the website | Data needs a sign-in. The API's description isn't public. Verity's schemas can't be reached through Supabase. The website sends its security headers |
| **Database rights** | Every role's rights, listed from a throwaway database with all changes | All tables force row-level security. No login can go around it or make roles. The worker reads no table directly, and the reader only Ask's three views |
| **Ask** | Code and existing tests | Read-only transaction for one person, one statement, 5 seconds, 1,000 rows |
| **AI path** | Code and existing tests | Nothing is connected. Without a switch, a model, a cleared input, a record and a reservation there is no call. No redirect is followed, so a key stays with its provider |
| **Uploaded files** | Code and existing tests | Read only inside the sandbox: no network, no rights, no secrets, limited memory and time. The worker itself only fingerprints them |
| **Website** | Search and headers | No raw HTML and no code from text. Scripts come only from the website itself |
| **Secrets** | gitleaks over the whole Git history, 136 commits, and every file | No leak. GitHub also blocks pushes with known kinds of keys |
| **Packages** | npm, NuGet, uv, and the sandbox's list against OSV | No known hole |
| **GitHub Actions** | Workflow and settings | May only read, holds no secret, and every action is fixed to a commit |

## Not checked

- Supabase's rules for passwords, and whether a second factor is required. Only the owner can see them.
- Real attacks, heavy load, and the workers on a server.
- Anything about a real provider except the six pilot requests.
