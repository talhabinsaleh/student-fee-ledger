# AI usage

**Tool:** Claude Code (Anthropic's CLI coding agent), used as a pair programmer throughout the project.

## What I used it for

| Part | How AI was used |
|---|---|
| Reading the brief | Turning the Bangla rules into a checklist of hard rules, each with its test idea (the "Correctness" table in `DECISIONS.md`). |
| Backend (.NET 8, EF Core) | Proposing the design (row lock per student, per-branch receipt counter, idempotency keys) and writing entities, services and controllers. I reviewed the design against the brief and checked every raw SQL statement. |
| Tests | Generating xUnit cases from my rule list (rounding table, Dhaka-day edges, concurrency scenarios with two API instances). |
| Frontend (React + TS) | Page layouts, Bangla UI text, the `useSubmitOnce` hook, print CSS. |
| Load test, Docker, CI, docs | Drafts, which I reviewed and edited. |

## Where the AI was wrong, and how I caught it

1. **The debounce hook had a side effect during render.** The first `useDebounced` cleared and set a `setTimeout`
   directly in the component body. That fires on every render and breaks under React StrictMode. I caught it
   reviewing the hook and replaced it with a `useEffect` with cleanup.
2. **The receipt modal would have printed the whole page.** The modal was rendered inside the page, so the print CSS
   that hid the page also hid the receipt. Noticed while writing the print rules; fixed by rendering the modal through
   a portal and hiding `#root` while printing.
3. **The first branch auto-select used `setState` inside `useEffect`.** The linter (`oxlint`) flagged it as a
   cascading-render pattern. I replaced it with a value derived during render.
4. **The load-test draft used the global `crypto.randomUUID()`**, which doesn't exist on older Node versions. Switched
   to `node:crypto` so it runs on any supported Node.
5. **The receipt-counter query could not run.** The AI wrote `SqlQuery<long>("UPDATE … RETURNING …").SingleAsync()`.
   EF Core tries to wrap that in a sub-select with `LIMIT`, and an `UPDATE` cannot be wrapped, so every payment
   failed. The C# compiled fine; the integration tests against real PostgreSQL in CI caught it. Fixed by
   materialising the rows with `ToListAsync()` and taking `Single()` in memory. I did the same for the `FOR UPDATE`
   queries.
6. **The connection pools were bigger than the database allows.** The tests used a 200-connection pool per API
   instance, while PostgreSQL's default limit is 100 connections. The concurrency tests failed with
   `53300 too many clients`. Fixed by sizing the pools (app 50, tests 30 per instance) below the server limit.
7. **The API refused to start on a fresh PostgreSQL.** The startup code opened a connection to `fee_ledger` before
   EF Core could create it, so on a clean server the app crashed with `database does not exist`. The load-test step
   in CI caught this, because it starts the API against an empty server, exactly like an evaluator's machine. Now
   the app creates the database itself on first start.

The same rule applied throughout: no money rule was trusted until a test proved it against a real PostgreSQL. That
covers the over-due check, gapless receipts, single reversal, idempotent double click, Dhaka days and fee freezing.
Several of the tests run two API instances against one database.
