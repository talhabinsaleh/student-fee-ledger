# Student Fee & Due Ledger

[![CI](https://github.com/talhabinsaleh/student-fee-ledger/actions/workflows/ci.yml/badge.svg)](https://github.com/talhabinsaleh/student-fee-ledger/actions/workflows/ci.yml)

A fee and due ledger for a multi-branch IT training institute. Cashiers admit students, take payments at any branch,
print receipts, reverse mistakes, and close each day with a collection report. All of it is done from the UI.

**Stack:** .NET 8 Web API · EF Core 8 + Npgsql · PostgreSQL 16 · Redis 7 · React 19 + TypeScript (Vite) · TanStack Query

| Document | What's inside |
|---|---|
| [`DECISIONS.md`](DECISIONS.md) | How every hard rule is enforced, assumptions where the brief is silent, the Redis choices, trade-offs, and production changes |
| [`AI_USAGE.md`](AI_USAGE.md) | Which AI tool was used where, and where it was wrong |

## At a glance

| | |
|---|---|
| ![Students](docs/screenshots/1-students.png) | ![Student account](docs/screenshots/2-student-account.png) |
| **Student list:** search by name or mobile, payable / paid / due | **Student account:** course-wise fees, discount, "টাকা নাও", every payment and reversal |
| ![Receipt](docs/screenshots/3-receipt.png) | ![Reverse](docs/screenshots/4-reverse.png) |
| **Money receipt:** printable; the 10-digit number starts with the branch code | **Reverse:** reason required; nothing is ever deleted |
| ![Daily collection](docs/screenshots/6-daily-collection.png) | ![Admission](docs/screenshots/5-admission.png) |
| **Daily collection:** Dhaka day; payments − reversals = cash in drawer | **Admission:** live fee / discount / payable preview |

More: [due report (bonus)](docs/screenshots/7-due-report.png) · [setup & fee history](docs/screenshots/8-setup.png) · [phone layout](docs/screenshots/9-phone.png)

### How the hard rules are guaranteed

| Rule | Guarantee |
|---|---|
| Never collect more than the due, even with many cashiers and app instances | `SELECT … FOR UPDATE` on the student row, then the due check against the locked balance, plus a DB `CHECK (paid_total <= total_payable)` |
| Receipt numbers: per branch, 10 digits, no gaps, no duplicates | A counter row per branch, incremented **inside** the payment transaction (a failed payment rolls its number back), plus unique indexes |
| Payments are never deleted or edited; reverse only once (then 409) | Database triggers reject `UPDATE`/`DELETE` on money tables, and a unique index on `reversals.payment_id` |
| A fee change never touches admitted students | Fees are snapshotted at admission, and a trigger freezes them |
| Days are Bangladesh days | UTC storage; Asia/Dhaka day ranges; the UI formats with `timeZone: 'Asia/Dhaka'` |
| A double click never pays twice | A synchronous ref guard in the UI, plus an `Idempotency-Key` stored with a unique index |

Full reasoning: [`DECISIONS.md`](DECISIONS.md).

### Architecture

```mermaid
flowchart LR
  UI["React 19 + TS (Vite)<br/>Bangla cashier UI<br/>TanStack Query"] -- "JSON / problem+json<br/>Idempotency-Key" --> API
  subgraph API["ASP.NET Core 8 API (stateless, N instances)"]
    C[Controllers] --> S["Services<br/>Catalog · Student · Payment · Report"]
  end
  S -- "EF Core + 3 raw SQL statements<br/>row locks, counters, triggers" --> PG[("PostgreSQL<br/>source of truth")]
  S -. "cache only, fail-open<br/>catalogue + reports" .-> R[("Redis")]
```

---

## Quick start

### Prerequisites
- **.NET SDK 8** or newer (`dotnet --version`). The project targets `net8.0` and also runs on a newer SDK or runtime.
- **Node.js 22 LTS** recommended (`node --version`). Running the UI needs 20.19+; the frontend tests (Vitest 5) need 22.12+.
- **PostgreSQL 13+** and **Redis 6+**. The easiest way is Docker; a local install works too.

### 1. Start PostgreSQL and Redis

```bash
docker compose up -d          # postgres:16 on 5432 (postgres/postgres, db fee_ledger) + redis:7 on 6379
```

Not using Docker? Any PostgreSQL works if the connection string points at it. The app creates its tables itself
(EF Core migrations run on startup).

### 2. Start the backend → http://localhost:8080

```bash
cd backend
dotnet run --project src/FeeLedger.Api
```

- Swagger UI: http://localhost:8080/swagger · Health: http://localhost:8080/health
- On first start it applies the database migrations (tables, constraints, immutability triggers).

Connections come from **environment variables**. The defaults are in `src/FeeLedger.Api/appsettings.json`:

| Variable | Default | Notes |
|---|---|---|
| `ConnectionStrings__Postgres` | `Host=localhost;Port=5432;Database=fee_ledger;Username=postgres;Password=postgres` | required |
| `ConnectionStrings__Redis` | `localhost:6379` | optional; empty = run without cache. If Redis goes down, the app keeps working. |
| `Cors__AllowedOrigins` | `http://localhost:5173,http://127.0.0.1:5173,http://localhost:4173` | comma-separated, or `*` |
| `Cors__AllowAnyLocalhost` | `true` | any `localhost` port is allowed (Vite moves to 5174 if 5173 is busy); set `false` in production |
| `Redis__KeyPrefix` | `feeledger:` | namespace for cache keys, so several environments can share one Redis |
| `ASPNETCORE_URLS` | `http://localhost:8080` | only to change the listen address |

Example with other servers:

```bash
ConnectionStrings__Postgres="Host=db.example;Database=fees;Username=app;Password=secret" \
ConnectionStrings__Redis="cache.example:6379,password=secret" \
dotnet run --project src/FeeLedger.Api
```

### 3. Start the frontend → http://localhost:5173

```bash
cd frontend
npm install
npm run dev
```

The backend URL comes from `VITE_API_BASE_URL` (default `http://localhost:8080`). To change it:

```bash
cp .env.example .env              # then edit VITE_API_BASE_URL
# or one-off:
VITE_API_BASE_URL=http://192.168.1.10:8080 npm run dev
```

### 4. Use it
1. **সেটআপ (Setup):** create a branch, then a program with its courses and fees.
2. Pick **your branch** in the "আমার ব্রাঞ্চ" dropdown at the top. Payments are taken in its name.
3. **ভর্তি (Admission):** name, mobile, program, courses, discount %. Saving shows the course-wise fee, the
   discount and the payable.
4. **শিক্ষার্থী তালিকা (Students):** search by name or mobile and open a student. Use "টাকা নাও" to take money,
   then "Reverse" (with a reason) on any payment.
5. **দৈনিক কালেকশন (Daily collection):** pick a branch and a date.
6. **বকেয়া রিপোর্ট (Due report, bonus):** due by program for a branch.

Want data immediately? With the backend running against an empty database:

```bash
node scripts/seed-demo.mjs        # 3 branches, 3 programs, 8 students, payments incl. a reversal
```

### Everything in Docker (optional)

```bash
docker compose --profile app up -d --build     # API → :8080, UI → :5173
```

---

## Tests

### Backend: unit + integration (xUnit)

```bash
docker compose up -d postgres                  # integration tests need a PostgreSQL server
cd backend
dotnet test
```

- The integration tests start the **real API in memory** (`WebApplicationFactory`) against a **throw-away database**.
  They create `fee_ledger_test_<random>` and drop it afterwards, so your data is never touched.
- Server: `TEST_POSTGRES`, default `Host=localhost;Port=5432;Username=postgres;Password=postgres`. The user must be
  allowed to create databases.
- The concurrency tests run **two API instances against one database**, like two production pods:
  - 60 simultaneous payments of ৳1,000 against a due of ৳10,000: exactly 10 succeed, the rest get 422, and the
    receipts are exactly 1..10.
  - 100 mixed succeeding and failing payments: receipts stay gapless and unique.
  - Double click with one idempotency key: one payment.
  - 10 simultaneous reversals of one payment: one succeeds, nine get 409.
  - Payments and reversals racing on one student: the balance stays consistent.
- The flow tests cover:
  - Half-up discount (87.5 → 88) and fee freezing after a course fee change.
  - Per-branch receipt prefixes and continuing numbers after a reversal.
  - Dhaka-day boundaries (00:15 Dhaka is still "today" although UTC says yesterday), back-dated entries, and a
    reversal on a later day at another branch (counted on the reversal day, under the original branch).
  - Future `receivedAt`, validation (422 with field errors), 404s, and search by name and mobile.
  - DB triggers that block `UPDATE`/`DELETE` on payments even with raw SQL.
- `TEST_REDIS=localhost:6379` makes the integration tests run with the Redis cache enabled too.

### Frontend: Vitest

```bash
cd frontend
npm test            # money/discount preview, Dhaka date helpers, mobile validation
npm run lint        # oxlint
npm run build       # type-check + production build
```

The CI runs the frontend tests with `TZ=America/New_York` to prove nothing depends on the computer's timezone.

### Acceptance check: every rule of the brief against a running API

```bash
node scripts/verify-requirements.mjs          # API defaults to http://localhost:8080
```

The script runs 37 checks, one or more per rule in §1.4–1.6 of the brief, and prints a ✅/❌ table. It creates its
own uniquely named data, so it is safe to run on a database that already has data. It checks:
- every endpoint;
- discount rounding and its 0–100, ≤ 2-decimal limits;
- whole-taka money;
- fee freezing;
- over-due 422, including 40 parallel cashiers;
- receipt format, per-branch series and no gaps;
- reverse once (then 409), reason required, a reversed number never reused, no delete or edit;
- future `receivedAt`;
- Dhaka-day counting of back-dated payments, and reversal-day counting under the original branch;
- double-click idempotency;
- payment/reversal races;
- search;
- problem+json errors;
- the bonus due report.

CI runs it against the API started with `dotnet run`, and again against the full Docker Compose stack.

### Load test (bonus)

```bash
# with the backend running on :8080
node loadtest/run.mjs
CONCURRENCY=100 DURATION=60 STUDENTS=2000 node loadtest/run.mjs     # heavier
```

The script needs no dependencies, only Node's built-in `fetch`. It creates its own branches, program and students,
then runs these phases:
1. Admissions.
2. Random payments from N concurrent "cashiers" across 3 branches.
3. Reads: list, detail and report.
4. 300 simultaneous payments on **one** student.
5. 20 double clicks with one idempotency key.
6. 20 simultaneous reversals of one payment.

It then **verifies through the API** that:
- no student is over-collected;
- `paid = Σ non-reversed payments` for every student;
- every branch's receipts are exactly `1..N` with its branch prefix;
- the contention, double-click and reversal phases had exactly the expected number of successes.

It exits non-zero on any violation and writes raw numbers to `loadtest/results/`.

#### Results

Run in GitHub Actions (`ubuntu-latest`, 2 vCPU, API + PostgreSQL 16 + Redis 7 on the same runner; one API
instance; info-level request logging on), 40 concurrent cashiers, 15 s, 500 students:

| Phase | Requests | Throughput | p50 | p95 | p99 | Result |
|---|---:|---:|---:|---:|---:|---|
| Admissions | 500 | 110/s | 301 ms | 1,084 ms | 1,171 ms | 500 × `201` |
| Payments, random students, 3 branches | 2,615 | **169/s (~10,000/min)** | 168 ms | 611 ms | 1,096 ms | 2,615 × `201`, 0 errors |
| Reads (list / detail / collection report) | 1,684 | 333/s | 111 ms | 193 ms | 272 ms | 1,684 × `200` |
| 300 simultaneous × ৳1,000 on **one** student (due ৳35,000) | 300 | — | 1,675 ms | 2,016 ms | 2,064 ms | **exactly 35 × `201`**, 265 × `422` |
| Double click: 20 × same `Idempotency-Key` | 20 | — | 65 ms | 92 ms | 92 ms | **1 × `201`**, 19 × `200` replay (same receipt) |
| Reversal race: 20 × reverse one payment | 20 | — | 87 ms | 102 ms | 102 ms | **1 × `201`**, 19 × `409` |

Verification afterwards: 502 students and 2,652 receipts across 3 branches. No over-collection, `paid` equals the
sum of live payments for every student, and every branch's receipts are exactly `1..N` (no gap, no duplicate).

The brief speaks of "hundreds of payments per minute" in admission season, and this small runner sustains about
10,000 per minute. The single-student contention phase is slow on purpose: those 300 requests queue on one row lock,
which is the price of never over-collecting. Every CI run repeats this test (`.github/workflows/ci.yml`).

---

## API

| # | Method & path | Purpose |
|---|---|---|
| 1 | `POST /branches` | Create a branch `{ name, code? }` (code 101–999, auto-assigned if omitted) |
| 2 | `GET /branches` | All branches |
| 3 | `POST /programs` | Create a program with courses `{ name, courses: [{ name, fee }] }` |
| 4 | `GET /programs` | All programs with courses and current fees |
| 5 | `PATCH /courses/{courseId}` | Change a course fee `{ fee }` (returns the fee history) |
| 6 | `POST /students` | Admission `{ name, mobile, branchId, programId, courseIds[], discountPercent }` |
| 7 | `GET /students` | Students with payable, paid and due. Query: `search`, `branchId`, `programId`, `hasDue`, `sort` (`recent` \| `name` \| `due`), `page`, `pageSize` |
| 8 | `GET /students/{studentId}` | Full account: per-course fee, discount share and payable; totals, paid, due; payments + reversals |
| 9 | `POST /students/{studentId}/payments` | Take money `{ branchId, amount, receivedAt? }` → receipt |
| 10 | `POST /payments/{paymentId}/reversal` | Reverse `{ reason, branchId? }` |
| 11 | `GET /branches/{branchId}/collections?date=YYYY-MM-DD` | Daily collection (Dhaka day) |
| ★ | `GET /branches/{branchId}/dues` | **Bonus:** branch due report by program |
| ★ | `GET /courses/{courseId}/fee-history` | Fee change audit trail |

- **Money** is whole taka (integers).
- **Time:** `receivedAt` is ISO-8601. A value without an offset is read as Dhaka time. Responses use `+06:00`.
- **Idempotency:** `POST` endpoints for admission, payment and reversal accept an `Idempotency-Key: <uuid>` header.
  Repeating a request with the same key returns the first result (`200` + `Idempotent-Replayed: true`) instead of
  creating a duplicate.
- **Errors** are `application/problem+json`:

```json
{
  "status": 422,
  "title": "Unprocessable entity",
  "detail": "Amount 9,000 is more than the due of 8,500 taka.",
  "code": "amount_exceeds_due",
  "due": 8500,
  "amount": 9000
}
```

Status codes: `400` unreadable body · `404` unknown id · `409` already reversed, duplicate or busy · `422` breaks a rule
(more than due, validation, future `receivedAt`) · `503` database down.

**Receipt numbers** are 10 digits: a 3-digit branch code followed by a 7-digit per-branch sequence. Branch 101's
first receipt is `1010000001`.

---

## Project layout

```
backend/
  src/FeeLedger.Api/
    Controllers/        HTTP endpoints (thin)
    Services/           CatalogService, StudentService, PaymentService (locking, receipts), ReportService
    Domain/             Entities, FeeCalculator, ReceiptNumber, DhakaTime, Mobile, AppException
    Data/               LedgerDbContext, Migrations (incl. immutability triggers), Migrator (advisory lock)
    Infrastructure/     Redis cache (fail-open, generation keys), problem+json error handler
  tests/FeeLedger.Tests/
    Unit/               rounding, receipt format, Dhaka time, mobile
    Integration/        full flows + concurrency against real PostgreSQL, two API instances
frontend/
  src/api/              typed fetch client, error → Bangla message mapping, idempotency keys
  src/lib/              Dhaka-time formatting, branch context, double-submit guard
  src/pages/            Setup, Admission, Students, StudentDetail (pay/reverse/receipt), Collections, Dues
loadtest/run.mjs        load + invariant test
scripts/seed-demo.mjs   optional demo data
docker-compose.yml      PostgreSQL + Redis (+ optional full stack)
```
