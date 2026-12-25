# Workflows and data flow

What happens from signing in to getting an answer, and where the data goes on the way. Asking a question has its own page: [How Ask works](ask.md).

## Using the app

```mermaid
flowchart TB
    A["Open Verity"] --> B{"Signed in?"}
    B -->|no| C["Sign in"]
    C --> D["Batches"]
    B -->|yes| D
    D -->|"New batch"| E["Choose the files it will hold"]
    E --> F["Batch page"]
    D -->|"select a batch"| F
    F --> G["Upload files"]
    G --> H["Finish batch"]
    H --> P["Answer questions,<br/>if there are any"]
    P --> Q["Approve the cleaning plan"]
    Q --> I["Verity prepares a copy"]
    I --> J["Look at the rows"]
    J -->|approve| K["Verity loads the clean rows"]
    J -->|reject| L["Revise batch"]
    L --> G
    D -->|"Ask"| M["Ask a question"]
    K --> M
    M --> N["Sentence, chart and table"]
```

*A person's way through the app. Preparing and loading are done by the workers, which the owner [has to start](../../development.md#5-run-the-workers-on-your-computer).*

| Address | Page | Needs sign-in |
|---|---|---|
| `/sign-in` | Sign in | No. Signed-in people go on to Batches |
| `/` | Batches | Yes |
| `/batches/:id` | One batch: files, questions, plan, preparation, review, load | Yes |
| `/ask` | Ask | Yes |
| `/activity` | Activity: workers, unfinished batches, history. [Its other pages](../../activity.md) show one batch, all emails and one email | Yes |
| Anything else | Goes to Batches | |

If the API answers 401, the website returns to the sign-in page and says that the session ended.

## The life of a batch

```mermaid
flowchart TB
    A["Collecting files"] -->|"Finish batch"| B["Finished<br/>files are locked"]
    B --> C["Check that files are unchanged"]
    C --> D["Measure the data"]
    D -->|"something only you know"| Q["Questions for you"]
    Q -->|"answers"| E["Write the cleaning plan"]
    D -->|"nothing to ask"| E
    E --> P{"Plan approved?"}
    P -->|"ask for changes"| Q
    P -->|reject| PR["Plan rejected"]
    P -->|approve| F["Clean a copy in the sandbox"]
    F --> O{"Result approved?"}
    O -->|"ask for changes"| Q
    O -->|reject| OR["Result rejected"]
    O -->|approve| G{"Do all checks pass?"}
    G -->|"no, at most two repairs"| E
    G -->|"still no"| X["Failed"]
    C -->|"something is missing or changed"| Y["Stopped"]
    G -->|yes| H["Awaiting review"]
    H -->|reject| R["Rejected"]
    H -->|approve| I["Approved"]
    I --> J["Loading"]
    J -->|"every row fits"| K["Loaded"]
    J -->|"a row is refused"| Z["Loading failed"]
    Z -->|"try the load again"| I
```

*The states of a batch. From Stopped, Failed, Plan rejected, Result rejected, Rejected or Loading failed, **Revise batch** goes back to Collecting files.*

Only **Loaded** is final. A revision has a higher number and keeps the history.

### Uploading a file

1. The browser works out the file's size and SHA-256 fingerprint and tells the API.
2. The API saves a row for the upload and returns a signed link. An identical file that was already accepted gets no link, because there is nothing to send.
3. The browser sends the file straight to private storage.
4. The browser tells the API it's done. The API reads the stored file and checks its size, fingerprint, encoding, columns and rows.
5. The file becomes **valid** or **rejected** with a reason. A valid file replaces the earlier one. A rejected one leaves it in use.
6. In the same transaction, an accepted file puts one email in the outbox.

### Preparing

The worker claims the batch for 20 minutes at a time and extends the claim while it works. It then goes through the steps in the diagram. While a person has to answer or approve, no worker holds the batch: it lets go, and claims it again afterwards. Every version of the plan needs its own approval, also after a repair, and so does what it cleaned. See [Questions and the first approval](../phase-3-approvals.md) and [The second approval](../phase-4-output-approval.md). Every row ends up in exactly one group, and the counts must add up: received = clean + set aside + exact copies. Details are in [Phase 4](../phase-4.md).

### Reviewing and loading

A listed approver sees every row before and after. The decision is stored with the fingerprints of what was decided on, and the load compares them again. Loading is one transaction, so either every clean row is saved or none is. Details are in [Phase 5](../phase-5.md).

### How a worker takes a job

All three workers follow the same pattern. The jobs are rows in the database, so there is no separate queue.

```mermaid
flowchart TB
    S["Worker starts"] --> A["Report a sign of life"]
    A --> B{"Is a job due?"}
    B -->|no| W["Sleep until woken,<br/>at most a minute"]
    W --> A
    B -->|"yes, claim it"| C["Do the work"]
    C -->|"done, or can't work"| D["Save the result"]
    C -->|"a passing problem,<br/>or asked to stop"| E["Back in the queue"]
    C -->|"worker is killed"| F["The claim runs out"]
    D --> B
    E --> B
    F --> B
```

*The loop of a running worker. After its last try, a job that goes back in the queue ends as failed instead.*

| | Prepare | Load | Email |
|---|---|---|---|
| Two workers can't take the same job | Row lock and a secret token | The same | The same |
| Claim runs out after | 20 minutes, extended while it works | 20 minutes, extended while it works | 10 minutes |
| Tries | 3 | 3 | 5 |
| Pause before the next try | 1, then 5 minutes | 1, then 5 minutes | 1, 5, 30, then 120 minutes |
| Asked to stop in the middle | Removes the sandbox and puts the batch back | Loads nothing and puts the batch back | Finishes the emails it holds, at most five |
| Doing it twice | One result for each revision | The database refuses a second load | Possible only if the worker dies between sending and saving. Both emails then have the same `Message-ID` |

A stop uses up one try. Problems that trying again can't solve, such as a changed file or a refused row, end the job at once with a reason.

## Where the data goes

```mermaid
flowchart TB
    F["CSV files<br/>on the person's computer"] -->|"signed link"| R[("Uploaded files<br/>never changed")]
    R --> C["Sandbox<br/>cleaning and checks"]
    C --> K[("Prepared files<br/>clean, set aside, copies")]
    K --> V{"Review"}
    V -->|approved| T[("Waiting area<br/>app.staging")]
    T -->|"one transaction"| Z[("analytics<br/>customers, policies, claims")]
    Z --> W["Three read-only views"]
    W --> Q["Ask"]
    Q --> B["Browser"]
```

*Files and rows follow the lines. Nothing goes to an AI model: [how Ask works](ask.md#privacy).*

| Data | Kept in | Changed later? |
|---|---|---|
| Uploaded file | Private storage, under `incoming/` | Never |
| Prepared result | Private storage, under `preparation/`, a new folder for each attempt | Never |
| Batch, uploads, runs, decisions, loads | `app` tables | Status only. Events and decisions are never edited |
| Approved rows | `analytics` tables | Never overwritten or deleted by the app |
| Questions and answers | Nowhere | They are gone when the page closes |

## From answer to chart

The API turns the rows into a sentence, key numbers, a chart type and the number of decimals. The website only draws them.

| Result | Shown as |
|---|---|
| Three or more periods in order | A line, with the highest and lowest point labelled |
| Two to 20 groups with a number each | Bars |
| Anything else, or more than 1,000 rows | Only the table |

The sentence, the chart and the table use the same number format, so they never disagree.

## Related

[Architecture](architecture.md) · [How Ask works](ask.md) · [Database](database.md) · [User manual](../user-manual/README.md)
