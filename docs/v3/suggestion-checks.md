# What Verity checks before it shows a suggested column

**A suggested column is now shown only if Verity can read the field from its name, and with a warning if the name says more.** Before 2 January 2027 it was enough that the column existed and that Verity knew some fact about it. AI is still off, so this changes nothing for anybody today.

[What was wrong](#what-was-wrong) · [What is checked now](#what-is-checked-now) · [What a person sees](#what-a-person-sees) · [What the tests show](#what-the-tests-show) · [What it can't do](#what-it-cant-do) · [Speed](#speed) · [What follows](#what-follows)

## What was wrong

In the [first evaluation](next-evaluation-results.md) the models made 18 mistakes, and [Verity accepted all of them](next-evaluation-results.md#what-veritys-checks-let-through).

| Step | Who does it | What happened before |
|---|---|---|
| 1. The questions and the columns to choose from | Verity | The names become topics, such as "policy, start" |
| 2. The choice | The model | It names a column or "unclear", and **nothing else**. It gives no reason and no evidence |
| 3. The check | Verity | Was the column offered? Is there any fact about it? Do two columns have the same facts? Is it taken twice? **Nobody asked about the field** |
| 4. The evidence | Verity | Every fact about the column, also that its values would fit *another* field |
| 5. The sentence | Verity | Always the same: "The facts about this column fit the field best." **Nothing had checked that** |
| 6. The decision | A person | They use the suggestion or answer the question themselves. Then the plan needs an approval |

So "Policy start" passed as the date of a damage: it is a date, it was offered, and there is a fact about it.

**The sentence could not appear while AI is off.** Then the API sends no suggestions, and the page shows none. Tests hold both.

**A second fault came to light.** The worker writes "1,234 of 2,000 rows", and this check read only numbers without a comma. So in files with 1,000 rows or more, Verity overlooked its own measurement of the values. That is repaired.

## What is checked now

Two questions are kept apart. **May this column be chosen?** That is the old check, unchanged. **Does its name speak for the field?** That is new, in [`Columns.cs`](../../backend/Verity.Api/Application/Columns.cs):

| The name | Example | What happens |
|---|---|---|
| says the field and nothing else | "Loss date" for `claim_date` | An ordinary suggestion |
| says the field and something more that may change it | "Premium 2019", "Age confirmed" | Shown with a warning |
| can be read in more than one way | "Age to", "Sector", "Branch" | Shown with a warning |
| says something else, or nothing that Verity knows | "Date claim was received" for `claim_date`, "Column 7" | Not shown. The question stays open |

- **Every field has its meaning in one table:** the topics that name it, and those that may stand beside it. Any other topic decides against the column. A new field needs one line there.
- **A word that Verity doesn't know never decides.** It makes the suggestion one that a person has to look at.
- **Also shown with a warning:** another column could be the field by its name, too few values look like the field or nobody measured them, the name has a number in it, or it says one thing with two words ("Branch location").
- **Evidence** is now only what is about this column *and* this field.
- **The check reads the full name, and nothing of it is sent.** What a model gets is the same as before.

No percentage is shown, because nobody has measured one.

## What a person sees

| Before | Now |
|---|---|
| "The facts about this column fit the field best." | "Its name can mean age, and most of its filled rows look like it. That doesn't prove that it is the right column." |
| Nothing | In bold: "The name says more than age, and that can change what it means. Look at your file before you use it." The button says "I looked, use this answer" |
| "The facts fit several columns, or none." | What really happened: no column was suggested, one was suggested twice, or Verity can't read the field from its name |

Whoever approves the plan reads the same warning there. Nothing is selected in advance, and no rule comes from a suggestion: as before, only a person's answer does that.

## What the tests show

No model was asked for any of this.

### The 60 saved replies, judged again

| | Before | Now |
|---|---|---|
| Wrong columns accepted | 10 | **0** |
| Guesses accepted | 8 | **0** |
| Right columns shown, of 126 | 126 | 118: 12 as ordinary suggestions, 106 with a warning |
| Right columns no longer shown | 0 | **8** |
| Questions left open | 54 | 80: the same 54, the 18 mistakes, and the 8 above |

- **This doesn't prove the check.** These files gave the idea for it.
- **The 8 are two questions in four arms:** "Contract opened" and "Contract closed" in P2. To Verity, opened isn't the same as started. So Gemma with reasoning still has 23 of its 25 right answers shown, 4 of them without a warning.
- **So many warnings are no surprise.** These files hold only what Verity's rules about names had left open.

The results of the evaluation stay as they were.

### New names

Two lists of names, each frozen before the code that it tests. Claude wrote both, and **nobody independent has reviewed them**. All of them are for the 14 fields that Verity has, because it can't be asked about others.

| | Names | Ordinary suggestion | With a warning | Not shown |
|---|---|---|---|---|
| **First list,** [127 names](../../backend/Verity.Api.Tests/Benchmark/column-meanings.json), frozen before the check | | | | |
| Right | 48 | 38 | 4 | 6 |
| Only a person can tell | 21 | 0 | 15 | 6 |
| Wrong | 58 | 0 | 19 | 39 |
| **Second list,** [70 names](../../backend/Verity.Api.Tests/Benchmark/column-meanings-2.json), frozen before the one change, run once | | | | |
| Right | 30 | 17 | 7 | 6 |
| Only a person can tell | 9 | **1** | 3 | 5 |
| Wrong | 31 | **1** | 8 | 22 |

**The limits were: no wrong or unsure name as an ordinary suggestion, and at most 15% of the right ones not shown.**

- **First list: missed at first, then held.** On the first run "Branch location" passed as `region`. The rule about two words for one thing came from that.
- **Second list: both limits missed.** "Age to" passed as `age`, because "to" counts as a filler word. "Sector" passed as `region`. And 6 of 30 right names (20%) weren't shown. Nothing was changed afterwards, so these are the honest numbers for names that the check hadn't met.

**False acceptances** are the 2 names above. Another 27 of the 89 wrong names are still shown, with the warning. **False refusals** are 12 of 78 right names, all with words Verity doesn't know or reads otherwise: Commencement, Valid until, Accident timestamp, Contribution, Years old, Decision, In force since, Insured until, Maturity, Enrolled, Compensation, Cost per annum.

### After the second list

**Later on 2 January 2027 the two names that had passed led to one more rule, and to a correction.**

- **A name that stops in the middle is incomplete:** "Age to" is one end of a range. So a name that ends with a word like "to", "for" or "per" gets a warning. Dates don't, because "Valid until" is complete.
- **Some words have a second common meaning:** a sector can be a region or a line of business. Eleven such words, such as segment, class, branch and stage, now bring a warning in place of an ordinary suggestion.
- **"Valid" alone no longer means a start.** "Valid until" was read as start *and* end, and refused.

| | Ordinary suggestion | With a warning | Not shown |
|---|---|---|---|
| First list: right, 48 | 39 | 4 | 5 |
| First list: unsure or wrong, 79 | 0 | 34 | 45 |
| Second list: right, 30 | 18 | 6 | **6 (20%)** |
| Second list: unsure or wrong, 40 | **0** | 13 | 27 |

The 60 saved replies end as before: 0 mistakes shown, 8 right answers held back.

- **This isn't a fresh result.** The rule was written with both lists in view. The table further up keeps the first numbers.
- **The 20% stays above the limit.** In these six names Verity misses the word for the field, or reads another topic. For the check, a name that it can't read is the same as a wrong name. Adding those words would only fit the list. Showing every unreadable name with a warning would also show more wrong ones. So neither was done.
- **On [new files](second-evaluation.md#without-a-model),** written after the rule: no wrong or unsure column without a warning, and 5 of 31 right ones not shown (16%).

## What it can't do

- **It reads names, not meaning.** A column with a wrong name and fitting values passes. Only somebody who knows the file can see that.
- **It knows English words from one list.** "Betrag" is an unknown word, so the question stays open.
- **The warning is no barrier.** Nobody has tested whether people read it, or press the button without looking.
- **It is about columns only.** What a code means, and how dates are written, have other checks.
- **"Looks likely"** beside an answer in V2's own questions comes from the worker's fixed rules, not from AI. Usually name and values fit. For ids and categories it can also rest on the values alone, if only one column fits. Nothing is ticked in advance.

## Speed

For one answer among 35 columns, the new check takes about 0.06 ms. The old one takes 0.19 ms, and building the summary 0.75 ms. It reads names and never rows, so a larger file costs nothing more. It adds no database query, no request and no package. Measured once, on one computer.

## What follows

**Verity's checks no longer stand in the way of a second evaluation, and they don't make a model safe.** The [roadmap](roadmap.md#the-next-step) has what that evaluation needs. In it, what a model chose and what Verity let through are counted apart, so a check that catches a mistake can't hide it.

The [second evaluation](second-evaluation.md) is a draft with new files. What is still too weak: too many right names are held back, and nearly every suggestion in hard files has a warning.
