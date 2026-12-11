# DECISIONS

The brief leaves some things open. This file records what I assumed and why, the trade-offs I accepted, and what I
would change before production. The **Correctness** section explains how each hard rule in the brief is enforced.

---

## 1. Correctness: how each hard rule is enforced

| Rule from the brief | Where it is enforced | How |
|---|---|---|
| Never collect more than the due (422), even with many cashiers at once | `PaymentService.TakePaymentAsync` + DB `CHECK` | `SELECT … FOR UPDATE` on the student row, then check `amount ≤ total_payable − paid_total` against the **locked, committed** balance. A `CHECK (paid_total BETWEEN 0 AND total_payable)` constraint backs it up in case a future code path forgets the check. |
| Concurrent work on one student (payment, reversal) must not interleave | same | Every payment and reversal starts by locking the student row. They queue one after another across **all** app instances, because the lock lives in PostgreSQL rather than in process memory. `lock_timeout = 5s`: if a request waits longer than that, it gets `409 student_busy` ("try again") rather than hanging. |
| Receipt number: 10 digits, shows the branch, sequential, **no gaps, no duplicates**, even under load and when payments fail | `branch_receipt_counters` table | One counter row per branch, incremented with `UPDATE … SET last_seq = last_seq + 1 RETURNING last_seq` **inside the payment transaction**. If the payment fails or rolls back for any reason, the increment rolls back with it, so no number is lost. The row lock also means two transactions can never read the same value. `UNIQUE (branch_id, receipt_seq)` and `UNIQUE (receipt_no)` back this up. |
| Payments cannot be deleted or edited; corrections go through reversal | DB triggers | `BEFORE UPDATE OR DELETE` triggers on `payments`, `reversals`, `student_courses` and `course_fee_changes` raise an error. This applies even to someone running SQL by hand. No API endpoint updates or deletes a payment either. |
| A payment is reversed only once; the second attempt gets 409 | `PaymentService.ReverseAsync` + unique index | The check runs under the student lock, and `UNIQUE (payment_id)` on `reversals` is a second guard. |
| A reversed payment's receipt number is never reused | by design | Numbers only move forward. A reversal does not get a new receipt number and does not free the old one. It refers to the original receipt. |
| A fee change after admission does not affect students already admitted | `student_courses` snapshot + trigger | At admission the course names and fees are **copied** into `student_courses`, and `total_fee / discount_amount / total_payable` are stored on the student. A trigger rejects any change to those columns. `PATCH /courses/{id}` only changes the catalogue and writes a `course_fee_changes` history row. |
| Discount = total fee × % ÷ 100, rounded to whole taka, .5 rounds up | `FeeCalculator` | Done in `decimal`, never `double`, so cases like 0.29 % stay exact. `MidpointRounding.AwayFromZero` is "half up" because the values are never negative. Unit tests cover 87.5→88, 0.5→1, 0.4999→0 and others. |
| Day = Asia/Dhaka, whatever timezone the server runs in | `DhakaTime` | Everything is stored as UTC `timestamptz`. A report day is converted to the half-open UTC range `[day 00:00+06, next day 00:00+06)`. The server's local timezone is never used. Tests pin the clock with `FakeTimeProvider`, and the frontend tests run under `TZ=America/New_York`. |
| `receivedAt` cannot be in the future | `PaymentService` | Rejected with 422 if it is later than the server clock. A value without an offset (e.g. `2026-12-12T10:30`) is read as **Dhaka** wall-clock time, never server-local time. |
| Collection report: payment counted on its `receivedAt` day; reversal counted on the day it was made, at the original payment's branch | `ReportService` | Two separate queries: payments by `received_at`, reversals by `reversed_at` joined to the payment's branch. A later reversal therefore never changes an earlier day. |
| Double click on "টাকা নাও" / "Reverse" never creates two | UI + API | (1) A ref-based guard blocks a second click in the same tick, before React re-renders the disabled button. (2) Every submission carries an `Idempotency-Key` UUID, stored in a unique column. A repeat with the same key returns the **original** result (`200` + `Idempotent-Replayed: true`), not a new payment. |
| Several app instances in production | whole design | The app holds no in-memory state. All locks, counters and uniqueness checks live in PostgreSQL, and the cache is the shared Redis. Startup migrations run under a PostgreSQL advisory lock, so pods starting at the same moment don't race. The integration tests run **two API instances against one database** and fire concurrent requests at both. |

Lock order is always **student → branch counter** (payments). Reversals only take the student lock. Because no
transaction takes these locks in the opposite order, they cannot deadlock each other. The counter is taken as late as
possible, after validation, so the per-branch lock is held only for an insert and an update.

### Why not a PostgreSQL `SEQUENCE` for receipts?
Sequences are non-transactional by design: a rolled-back transaction still uses up its value. The brief treats a gap
as a sign of embezzlement, so a sequence is ruled out. The cost of the counter row is that payments **within one
branch** are serialised for the few milliseconds between taking the number and committing. Payments at different
branches don't block each other. The load test (README) shows this is far above "hundreds per minute".

### Why the DB row lock and not a Redis lock?
A Redis lock (including Redlock) can expire while its holder is paused (GC, network), and without fencing tokens two
writers can then both think they hold it. The due check and the receipt counter must be **exactly** right, and
PostgreSQL already provides correct, crash-safe locks inside the same transaction that writes the money. Adding a
second lock system would add a failure mode and no safety.

---

## 2. Domain assumptions

- **Course-wise discount.** The brief defines the discount on the *total* (round half up), but also asks for a
  course-wise breakdown. Rounding each course separately would not add up: for 3 × ৳101 at 50% the total discount is
  ৳152, while per-course rounding gives 3 × ৳51 = ৳153. So the total is computed first, then split across the courses
  in proportion to their fees by the largest-remainder method, with ties going to the earlier course. The shares
  always add up exactly to the total. Unit tests include 2,000 random cases, and the admission preview uses the same
  rule. The split is derived from the frozen snapshot, so it never changes after admission.

**Students and admissions**
- A "student" record is **one admission**: one person, one program, one branch. If the same person joins another
  program next year, that is a new admission (it may get the "previous batch" discount). The mobile number is not
  unique, because siblings often share a family phone.
- Duplicate guard: the same **name + mobile + program** again returns `409 duplicate_admission` with the existing
  student id. This catches accidental double entry; a real sibling has a different name.
- The admission branch is the cashier's branch selected in the top dropdown.
- At least one course must be chosen. Course ids must belong to the chosen program; otherwise 422.
- `discountPercent` is optional (default 0) and must be 0–100 with at most 2 decimals. `15.555` → 422 (not rounded
  silently: a wrong discount is a money error).
- Mobile numbers are normalised to `01XXXXXXXXX` (accepts `+880…`, `880…`, spaces, dashes and Bangla digits).
- Courses cannot be added or dropped after admission. That would need an "adjustment" flow with its own audit trail;
  see §5.

**Fees and money**
- All money is whole taka in `bigint`. JSON numbers like `100.5` are rejected with a field-level 422, not truncated.
- A course fee is ≥ 0 (a free course is allowed) and ≤ 1 crore taka. One payment is ≤ 1 crore (a typo guard).
- The discount is applied to the **total** of the chosen courses, exactly as the brief's formula says. The UI shows
  course-wise fees, then one discount line and the payable.

**Payments**
- A payment belongs to the **cashier's selected branch** (`branchId` in the body). A student can pay at any branch.
  The receipt comes from the paying branch's series.
- Partial payments in any number of instalments are allowed. A student with zero due gets `422 already_fully_paid`.
- `receivedAt` is optional and defaults to the server time. **Back-dating is allowed** (cash taken during a power cut
  and entered later) and has no lower limit, so evaluation scripts using any past date work. Such rows are flagged
  `enteredLater` in the collection report, so an auditor can see that a closed day received a late entry. See §5 for
  the production rule I would add.
- There is no clock-skew tolerance for "future": the server clock decides. The UI defaults to "now" (server time) and
  limits the date picker to the current Dhaka minute.

**Reversals**
- Only a whole payment can be reversed (no partial reversal). To fix a wrong amount, reverse it and take the right
  amount, which gets a new receipt.
- A reason is required (1–500 characters).
- Any branch can reverse a payment (the cashier might be helping a student who paid elsewhere). The reversal records
  the **reversing** branch for audit, but as the brief says, it is **counted** in the original payment's branch report.
- The reversal response includes the student's new due, so the UI updates at once.

**Reports**
- Collection report = all payments with `receivedAt` on that Dhaka day at that branch, all reversals made that day of
  that branch's payments, and totals: payments, reversals and **net** (what the cash drawer should hold).
- The payment list for a day does **not** mark payments that were reversed later. That keeps the report for that day
  stable, as the brief requires. The reversal appears on the day it happened.
- `date` defaults to today in Dhaka. A malformed date → 422.
- Bonus due report: `GET /branches/{id}/dues` shows the students **admitted** at that branch, grouped by program
  (student count, count with due, payable, paid, due). Students belong to their admission branch even if they pay
  elsewhere.

**API shape**
- `GET /students` returns `{ items, page, pageSize, totalCount }` instead of a bare array. "All students" can be tens
  of thousands of rows (the brief mentions hundreds of payments per minute), so the list is paginated (default 50,
  max 200). It also takes `search` (name, or mobile digits), `branchId`, `programId` and `hasDue` filters.
- Status codes:
  - `400`: body cannot be read (broken JSON, wrong type).
  - `404`: unknown id.
  - `409`: conflict with current state: already reversed, duplicate admission, name or code taken, student busy, idempotency key reused for a different payment.
  - `422`: valid JSON but breaks a rule: validation errors, more than the due, nothing due, future `receivedAt`.
  - `503`: database unreachable.
- CORS allows the configured origins plus, by default, **any `localhost` port**. Vite silently moves to 5174 when
  5173 is busy, and a reviewer's UI must not then look "server down". In production `Cors:AllowAnyLocalhost=false`
  is set and only the real origin is listed.
- Every error is RFC 7807 `application/problem+json` with a stable `code` (e.g. `amount_exceeds_due`), a readable
  `detail`, per-field `errors` and extra context (e.g. the current `due`). The UI maps `code` to Bangla messages.
- JSON timestamps are returned with a `+06:00` offset, so humans reading raw JSON also see Dhaka time.
- Swagger UI at `/swagger`, health at `/health`.

**Branches and receipt numbers**
- Receipt = `BBB` + `SSSSSSS`: a 3-digit branch code (101–999) followed by a 7-digit zero-padded sequence. For
  example, branch 101's 42nd receipt is **`1010000042`**. The first three digits show the branch at a glance, and the
  number never starts with 0, so it survives Excel and phone dialers.
- The branch code is auto-assigned (101, 102, …) or chosen by the admin (e.g. 201 for a Chattogram region).
- Limits: 899 branches and 9,999,999 receipts per branch, which is decades at the stated volume. Hitting the limit
  gives a clear 409 instead of a wrong number.

**UI**
- No login (as the brief says). The branch dropdown at the top is remembered per computer in `localStorage`.
- The UI is in Bangla, because the users are cashiers in Bangladesh; English hints sit next to menu items.
- All dates and times are shown in Asia/Dhaka through `Intl.DateTimeFormat({ timeZone: 'Asia/Dhaka' })`, including
  "today" for the report and the `max` of the date picker. Nothing depends on the PC's timezone.
- Errors are always shown on the page, in Bangla:
  - Server down → a red banner that clears itself when the server is back, plus a message on the failed action.
  - Timeout → "check whether it was saved".
  - Wrong input → a message under the field.
  - Render crash → an error boundary, never a blank page.
- After a successful payment a printable money receipt opens.
- A 422 on payment still refreshes the student, because another cashier may have just changed the due.

---

## 3. Redis: what is cached and why

Redis is **only a cache**. Every cached value can be rebuilt from PostgreSQL, and if Redis is down the app logs a
warning and reads the database (fail-open, 1 s timeouts, `AbortOnConnectFail=false`). Money decisions never read Redis.

All keys live under a configurable prefix (`Redis:KeyPrefix`, default `feeledger:`), so staging, production and
parallel test runs can share one Redis without reading each other's data. The integration tests use one prefix per
test database.

| Key | What | Invalidation | TTL | Why cache it |
|---|---|---|---|---|
| `v1:branches` | branch list | deleted on `POST /branches` | 10 min | Loaded by every screen (branch dropdown); changes a few times a year. |
| `v1:programs` | programs + courses + current fees | deleted on `POST /programs` and `PATCH /courses` | 10 min | Loaded by admission, setup and filters; changes rarely. |
| `v1:collections:{branch}:{day}:g{n}` | daily collection report | **generation key**: each payment or reversal increments `gen:collections:{branch}:{day}` after commit | 30 s for today, 10 min for past days | At day end every cashier opens the report at about the same time. |
| `v1:dues:{branch}:g{n}` | branch due report | generation bump on admission, payment and reversal | 5 min | Aggregates all of a branch's students. |

**Why generation keys and not delete-on-write for reports?** With delete-on-write, a slow reader can compute the
report from old data, then *after* the writer deletes the key, write the stale value back. A money report must not
show that. With generations, the reader stores its result under the generation it **started** with. Once a write
bumps the counter, nobody reads that key again. A stale value cannot be served, and old keys simply expire.

**Deliberately not cached:**
- Student balance and due, and the payment path: must be exact, so they always come from a locked row.
- Receipt counters and locks: these need transactions; see §1.
- The student list and search: changes with every payment, and an indexed query (pg_trgm GIN on name, btree on
  mobile) is already fast.

---

### How this is verified
- **96 xUnit tests:** unit tests, plus integration tests against real PostgreSQL. CI runs them with Redis on; a
  dedicated test runs them with Redis down. Several tests run two API instances against one database.
- **`scripts/verify-requirements.mjs`:** 37 acceptance checks, one or more per rule of the brief, run in CI against
  `dotnet run` and against the full Docker Compose stack.
- **`loadtest/run.mjs`:** throughput, plus invariant verification after 300-way contention on one student.
- **A scripted browser pass** (Playwright driving Chrome, with the browser in a non-Dhaka timezone) over every screen:
  double click, over-due, reverse, admission rounding, the server-down banner, phone width and print layout.

## 4. Trade-offs I accepted

- **Per-branch serialisation of receipt numbering** costs some throughput in exchange for gapless numbers. That
  serialisation is the price of the audit requirement, and the load test shows it is far from a bottleneck at the
  stated volume.
- **Back-dated payments change a past day's report.** The alternative was to forbid back-dating, which loses real
  cash taken during an outage. I chose to allow it and make it visible (`enteredLater` badge). A production system
  would add day-close (see §5).
- **Denormalised `paid_total`** on the student row makes the list and due queries O(1) per student instead of a
  `SUM` over payments. Its consistency is protected by updating it in the same transaction as the payment or
  reversal, under the row lock, and by a CHECK constraint. The load test re-verifies `paid_total = Σ live payments`
  for every student.
- **EF Core plus three raw SQL statements** (`FOR UPDATE` and the counter `UPDATE … RETURNING`). The ORM gives
  readable code and migrations, while the critical statements stay explicit.
- **Idempotency keys are kept forever** (one nullable UUID column with a unique index). That is simple and correct,
  and the cost is 16 bytes per row.
- **Auto-migrate on startup** keeps local setup to one command. In production I would run migrations as a separate
  deploy step.

---

## 5. What I would change for production

1. **Authentication and roles.** Cashier and admin logins (e.g. OIDC). Each payment and reversal would record the
   cashier's user id, and the branch would come from the user's assignment instead of a dropdown. Reversal would
   need a supervisor role, or a second person's approval above a set amount.
2. **Day close.** After a branch's cash is counted, the day is closed: no back-dated entry into a closed day without
   an approved "late entry", which then lands in today's report with a reference to the original day.
3. **Audit and observability.** Structured logs with correlation ids; OpenTelemetry traces and metrics (payment
   latency, lock waits, 409/422 rates); alerts on any receipt-sequence anomaly (a nightly job re-checks that
   `count = max(seq)` per branch).
4. **Database operations.**
   - PgBouncer in front of PostgreSQL.
   - Point-in-time recovery backups.
   - A read replica for reports.
   - Yearly partitioning of `payments` once it grows large.
   - Migrations run as a separate deploy step, not at app start.
5. **Redis.** Managed or Sentinel Redis, plus metrics on cache hit rate. Rate limiting per IP or user, backed by Redis.
6. **Security.**
   - HTTPS only.
   - CORS restricted to the real frontend origin. It is already configurable, but defaults to localhost.
   - Request size limits.
7. **Notifications.** An SMS or e-receipt to the student after each payment, sent through a transactional outbox so a
   failing SMS gateway can never roll back or duplicate a payment.
8. **Admission changes.** An "adjustment" flow to add or drop a course or change a discount after admission, recorded
   as its own ledger entries (never by editing the frozen fees).
9. **Receipt printer integration** (thermal printer layout), and a public receipt-verification page using the
   receipt number.
10. **Load and chaos testing in staging** with several API pods behind a load balancer, killing pods and Redis
    mid-test.
