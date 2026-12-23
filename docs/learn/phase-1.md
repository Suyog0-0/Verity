# Phase 1: Invented data

> **In simple words:** We made pretend insurance files and hid known mistakes in them. That lets us measure how well Verity finds and fixes problems.

| | |
|---|---|
| **Status** | Completed |
| **Built** | 21 December 2026, commit `7587177` |

## Goals and requirements

**Goals**

- Create realistic customer, policy and claim files without any real data.
- Plant a known number of mistakes and keep a private list of them.

**Requirements**

- The same seed must always give the same files.
- The cleaning engine must never be able to see the list of mistakes.
- Every file stays well below 50 MB.

## Architecture at a glance

| Topic | In this phase |
|---|---|
| Design decisions | Correct data is made first and then damaged, one mistake for each row. A private seed keeps the public code from revealing the answers |
| APIs and integrations | None. It's a program for the command line |
| Database changes | None |

## How it was built

Verity's agent will clean messy insurance files. To know whether it does a good job, we need files whose every mistake we know in advance. This phase builds those files, plus a private answer key that lists every mistake.

## 1. What we built

| File | Where | What |
|---|---|---|
| `data_gen/generate.py` | in the repo | Makes the three CSV files and the answer key |
| `data_gen/test_generate.py` | in the repo | 9 tests, and one for the scorer added later |
| `data/customers.csv`, `policies.csv`, `claims.csv` | `data/`, **ignored by Git** | The files you'll upload to Verity |
| `planted_errors.csv`, `manifest.json` | `~/verity-eval/`, **outside the repo** | The answer key. The agent must never see it. |
| `VERITY_DATA_SEED` | your local `.env` only | The private seed that decides every random choice |

The generator uses Python's standard library (`random`, `hmac`, `hashlib`, `csv`), plus `python-dotenv`, which is already a worker dependency, to read `.env`.

## 2. The three datasets

| File | Columns | Rows (about) |
|---|---|---|
| customers.csv | customer_id, age, gender, region, join_date | 5,030 (5,000 customers + 30 duplicates) |
| policies.csv | policy_id, customer_id, type, premium, start_date, end_date | about 8,000 |
| claims.csv | claim_id, policy_id, claim_date, amount, status | about 4,700 |

- Each file is about 0.2–0.4 MB, far below the 50 MB limit.
- Ids are `C` + 5 digits for customers, `P` + 6 digits for policies and `CL` + 6 digits for claims, numbered from 1.
- The exact policy and claim counts depend on your seed.

**How the generator builds them (the clean data):**
- Each customer has 1–3 policies (health, motor, home or life), and each policy has 0–3 claims.
- A policy starts after the customer joined. Life policies run 10 years; the others run 1 year.
- A claim falls inside its policy's dates and never after a fixed "today" (30 June 2026). The code never reads the real clock, so the output doesn't change from day to day.
- Premiums and claim amounts depend on the policy type, so a life claim is much larger than a motor claim.

## 3. The planted errors (745 in total)

| Error | customers | policies | claims | What it looks like (illustrative) |
|---|---|---|---|---|
| Age out of range | 25 | | | 250, 999, 150, -3 |
| Missing value | 40 | 30 | 30 | an empty cell |
| Inconsistent region | 150 | | | `EAST`, `Northern`, `N.`, `Centre` |
| Mixed date format | 120 | 80 | 60 | `DD/MM/YYYY`, `Mon DD, YYYY`, `DD Mon YYYY`, `YYYY/MM/DD` |
| Duplicate row | 30 | 20 | 20 | an exact copy of a row |
| Id that matches nothing | | 30 | 25 | a customer or policy id above the highest real one |
| Negative amount | | 15 | 30 | a premium of `-412.50` |
| Claim before the policy started | | | 40 | a claim dated months before its policy's start |

**Clean first, then break.** `make_clean()` builds correct data. `plant()` then damages chosen rows and writes down each change in the answer key:
```python
key.append({..., "planted_value": as_text(planted), "true_value": as_text(row[column])})
row[column] = planted
```

**One error per row.** `plant()` shuffles the row numbers once, then takes rows from that list with `free.pop()`. A row that's been used is gone from the list, so two errors can't land on the same row. Duplicates are copied from rows that are still clean. Each mistake has exactly one cause.

**Unambiguous dates.** `03/04/2020` could mean 3 April or 4 March. The `day/month/year` style is only used when the day is above 12, so every messy date has exactly one correct reading.

## 4. Why the seed is private

A **seed** is the starting number for a random generator. The same seed always gives the same "random" choices, which makes the data **reproducible**.

The code is public. If the seed were public too (Phase 1 started with `42`), anyone could run the code and recreate the exact answer key. So the production seed is **private**: a 256-bit random value stored only in your `.env` as `VERITY_DATA_SEED`.

**Why we replaced Python's usual generator.** `random.Random` (the Mersenne Twister) is fast but **not** cryptographically secure. With enough of its output, someone can rebuild its internal state and predict everything it would choose next. The agent sees the CSVs, which are output of that generator, so in theory it could work out which rows were broken.

`SecretRandom` keeps all of `random.Random`'s helpers (`randint`, `choice`, `shuffle`, `uniform`), but takes its raw bits from **HMAC-SHA256 in counter mode**:

```python
block = hmac.new(key, counter.to_bytes(8, "big"), hashlib.sha256).digest()
```

The key is a SHA-256 hash of the seed. Each block depends on the key and a counter (0, 1, 2…). Without the key, the blocks can't be predicted, and the output can't be reversed to find the key. This is a standard way to build a deterministic, cryptographically strong generator from standard-library parts.

The real protection is still **keeping files apart**: the agent and its sandbox never receive `.env`, the seed or `~/verity-eval` (section 7). The strong generator is a second layer of defence.

## 5. How to set it up (a fresh clone)

The CSVs and the key are never committed, so every clone creates its own.

1. Create a private seed and add it to `.env`. Don't paste it anywhere else:
   ```bash
   python3 -c 'import secrets; print("VERITY_DATA_SEED=" + secrets.token_hex(32))' >> .env
   ```
2. Generate the data and the key:
   ```bash
   uv run --project worker python data_gen/generate.py
   ```
3. Run the tests:
   ```bash
   uv run --project worker pytest data_gen
   ```

The generator **refuses to run** if `VERITY_DATA_SEED` is missing, or isn't at least 64 lowercase hex characters (256 bits). It never falls back to a built-in seed.

Your seed gives you your own dataset. It's different from anyone else's, but the error counts and columns are the same. Keep the seed, because you need it to regenerate exactly the same files later.

Options: `--customers 5000`, `--out data`, `--answer-key-dir ~/verity-eval`. If you don't pass the key folder, it comes from `VERITY_EVAL_DIR` in `.env`.

## 6. The answer key and fingerprints

`~/verity-eval/planted_errors.csv` has one line per planted error. This example is made up; real key rows never go into the public repo:

| file | row_id | column | error_type | planted_value | true_value |
|---|---|---|---|---|---|
| customers.csv | C0xxxx | region | inconsistent_region | Northern | North |

- **`true_value`** is the correct value before it was broken. Phase 4 uses it to check both whether the agent **found** an error and whether it **fixed** it correctly. Sometimes the right answer is to *set the row aside*: for an age of 250, nobody can know the real age.
- **`manifest.json`** stores the row count, size and **SHA-256 fingerprint** of each CSV, and never the seed. A fingerprint is a short code computed from every byte of a file; change one byte and the fingerprint changes completely. Before scoring, Phase 4 can recompute the fingerprints of the uploaded files and compare them with the manifest, so we know the key matches the files.

## 7. Keeping the key and the seed away from the agent

| Protection | How |
|---|---|
| Key outside the repo | The generator refuses a key folder inside the repo, **including through a symbolic link**, because it checks the real resolved path |
| Key outside the data folder | The generator refuses a key folder inside the output folder, because the sandbox will read that folder |
| Only you can read it | Folder `700`, files `600`, set when the files are created |
| Seed only in `.env` | `.env` is git-ignored and `600` |
| Sandbox gets nothing secret | The sandbox gets only its input, code and output folders, and **no environment variables** from your shell. We tested it with fake secrets exported: none appeared inside the container. |

If the agent could read the key or the seed, it could "cheat" by copying answers instead of finding errors. Then the score would mean nothing.

**Scoring.** `data_gen/score.py`, added in Phase 4, runs outside the sandbox and compares a finished result with the key. It prints totals only.

## 8. The tests

The tests use the public test seed **"1234"**, never your private seed. They write only to pytest's temporary folders, and a safety fixture checks that the real key's files are unchanged afterwards. It checks only their size and modification time, never their contents.

1. Same seed gives the same bytes; a different seed gives different files. The manifest fingerprints match the files, and the manifest contains no seed.
2. Exact column headers, 5,000 unique customers, every file under 50 MB.
3. Exactly the planned number of each error: 745 in total.
4. Every key entry is really in the files, and each duplicate appears exactly twice.
5. **Every row not in the key is completely clean.** Ids are unique apart from planted duplicates. Values are valid, ids match, policies start after the customer joined, and claims fall within their policy's dates. This makes scoring exact: anything else the agent flags is a false alarm. We checked that this test catches a deliberately broken row.
6. Every planted value is really wrong. Each messy date is read back from the file and must mean its true date.
7. The key folder is `700` and its files are `600`.
8. Writing the key inside the repo, inside the data folder, or through a symbolic link is refused.
9. Production generation refuses a missing seed, and refuses weak seeds such as `42` or `1234`, non-hex values, and anything under 256 bits.

## 9. The secret-scanner fix

`scripts/secret_scan.sh` copies every file Git would commit and scans the copies with gitleaks. It now does four things:
- It **counts and skips** tracked files deleted on disk; there's nothing left in them to scan.
- It **fails unless every existing file was copied**, so nothing is skipped silently.
- It works with macOS's built-in `openrsync`, which lacks Linux's `--ignore-missing-args`.
- It **fails on any copy error**, for example an unreadable file.

Tested: a fake token in a tracked file made the scan fail without printing the token.

## 10. Not in this phase

- Uploading, detecting files and loading them: later phases.
- The cleaning agent, and scoring it against the key: Phase 4.
- Cells containing text that looks like instructions to the AI (prompt injection) are not planted. The spec doesn't list them, but they would be a good test to add in Phase 4.

## Testing and validation

The tests are described in section 8. They passed again on 23 December 2026: 10 of 10.

## Outcome

Three files with 745 planted mistakes, and a private answer key to compare results with.

## Known limitations

- Invented data is tidier than real data. Only the listed kinds of mistake occur.
- No cell contains text that tries to give an AI instructions.

## What changed later

- `data_gen/score.py`, which compares a result with the answer key, was added in [Phase 4](phase-4.md#15-keeping-the-answer-key-secret).
- The generator's own list of spellings and date formats later became approved rules for these files.

## Related

[Phase summary](phase-summary.md) · Previous: [Phase 0](phase-0.md) · Next: [Phase 2](phase-2.md)
