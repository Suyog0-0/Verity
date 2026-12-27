# Verity documentation

Everything about Verity in one place. New here? Read the [phase summary](phase-summary.md). Want to use the app? Open the [user manual](user-manual/README.md).

## Using Verity

| Page | What you learn |
|---|---|
| [User manual](user-manual/README.md) | What Verity does, and where to find what |
| [Getting started](user-manual/getting-started.md) | Signing in and finding your way |
| [Batches](user-manual/batches.md) | Status, adding files, revising |
| [Questions and the cleaning plan](user-manual/cleaning-plan.md) | Answering questions, approving the plan and the result |
| [Reviewing a batch](user-manual/reviewing-a-batch.md) | Checking rows, approving, rejecting |
| [Asking questions](user-manual/asking-questions.md) | Good questions, progress, answers |
| [Charts and tables](user-manual/charts-and-tables.md) | Finding exact values |
| [Troubleshooting](user-manual/troubleshooting.md) | What to do when something doesn't work |
| [Demo script](../demo.md) | Showing Verity to someone in five minutes |

## Versions

| Page | What you learn |
|---|---|
| [Versions](../versions.md) | What V1, V2 and V3 are, and which one is live |
| [V3 architecture](../v3/architecture.md) | How AI agents fit in. **Built without an AI provider, not released** |
| [V3 roadmap](../v3/roadmap.md) | Milestones, branches and open decisions |
| [Is V3 ready?](../v3/release-readiness.md) | What is ready, what is missing, and what only the owner can do |

The pages of phases 0 to 7 below tell how V1 was built, and most say what changed later. The other pages describe V2.

## The project

The [phase summary](phase-summary.md) has the overview, the timeline, the outcome and the verification record.

| Phase | Name | Status |
|---|---|---|
| [0](phase-0.md) | Foundation | Completed |
| [1](phase-1.md) | Invented data | Completed |
| [2](phase-2.md) | AI model connection | Completed |
| [3](phase-3.md) | Uploads and batches | Completed |
| [4](phase-4.md) | Data preparation | Completed |
| [5](phase-5.md) | Human review and loading | Completed |
| [6](phase-6.md) | Ask questions in plain English | Completed |
| [7](phase-7.md) | Deployment and finishing touches | Completed. Hosting the workers is on hold by choice |

These phases built V1. [V2](phase-summary.md#version-2) followed, with [questions and a first approval](phase-3-approvals.md), [unfamiliar columns](phase-4-columns.md), a [second approval](phase-4-output-approval.md) and [text files](phase-5-text-files.md). V2 is the live version.

The [original brief](../../Verity_prompt.md) shows what was planned at the start.

## How it works

| Page | Diagrams |
|---|---|
| [Architecture](technical/architecture.md) | [The whole system](technical/architecture.md#the-whole-system), [the workers](technical/architecture.md#the-workers), [inside the API](technical/architecture.md#inside-the-api) |
| [Workflows and data flow](technical/workflows.md) | [Using the app](technical/workflows.md#using-the-app), [the life of a batch](technical/workflows.md#the-life-of-a-batch), [where the data goes](technical/workflows.md#where-the-data-goes) |
| [How Ask works](technical/ask.md) | [Message by message](technical/ask.md#one-question-message-by-message), [every way it can go](technical/ask.md#every-way-it-can-go) |
| [Database](technical/database.md) | [Batches and files](technical/database.md#batches-and-files), [from preparation to loading](technical/database.md#from-preparation-to-loading), [approved data](technical/database.md#approved-data) |
| [API](technical/api.md) | |

## Running and changing it

| Page | For |
|---|---|
| [Developer guide](../development.md) | Running Verity on your own computer, tests |
| [Deployment guide](../deployment.md) | Hosting, releases, settings, health checks, and the plan for a worker server, which is on hold |
| [Activity and emails](../activity.md) | What the pages show, what an email says, and when one is sent |
| [Batches on hold](../batch-holds.md) | Holding and releasing a batch, and which ones are held |
| [Release of phases 3 to 5](../release-phases-3-5.md) | What was released and tested, and the open proposals |
| [Code map](../code-map.md) | Finding code without reading everything |
| [Design notes](../design.md) | How the app looks, and why |
| [Waiting](../loading.md) | Every loading state, its message, and what happens when it fails |
| [Technical debt](../technical-debt.md) | What could be better in the code, and when it is worth doing |
