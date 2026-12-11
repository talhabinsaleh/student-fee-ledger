# AI usage

**Tool:** Claude Code (Anthropic's CLI coding agent), used as a pair programmer for the whole project.

| Part | What the AI did | What I did |
|---|---|---|
| Brief | Turned the Bangla rules into a checklist of hard rules, each with a test idea | Checked the list against the PDF and decided the open questions (`DECISIONS.md`) |
| Backend | Proposed the design (student row lock, per-branch receipt counter, idempotency keys, DB triggers) and wrote the code | Reviewed the design against the rules, read every raw SQL statement, ran the tests |
| Frontend | Pages, Bangla text, the double-submit guard, print CSS | Clicked through every screen; listed the visual and UX fixes |
| Tests and tooling | xUnit and Vitest cases, the acceptance script, load test, Docker, CI | Decided what had to be proven, and read the failures |
| Docs | Drafts of README, DECISIONS and this file | Reviewed and edited |

## Where the AI was wrong, and how it was caught

I only trusted the code once something proved it: tests against a real PostgreSQL, CI, the acceptance script, and a
scripted browser pass. These are the real mistakes they caught.

**Caught by tests and CI**
1. **Every payment failed.** `SqlQuery<long>("UPDATE … RETURNING …").SingleAsync()` compiled fine, but EF Core wraps
   the SQL in a sub-select with `LIMIT`, and an `UPDATE` cannot be wrapped. Fixed by using `ToListAsync()` and then
   `Single()`, and the same for the `FOR UPDATE` queries.
2. **Too many connections.** The tests used a 200-connection pool per API instance, against PostgreSQL's default
   limit of 100, so the concurrency tests failed with `53300 too many clients`. The pools are now sized below the
   server limit.
3. **Crash on a fresh server.** The app opened a connection to `fee_ledger` before creating it, so on a clean
   PostgreSQL it crashed with `database does not exist`. The CI load-test step, which starts from an empty server like
   a reviewer's machine, caught it. The app now creates the database on first start.

**Caught by my review and the end-to-end audit**

4. **Wrong Node version in the README.** It said Node 18+, but Vite 8 needs 20.19+ and Vitest 5 needs 22.12+. Fixed
   the README, and added `engines` and `.nvmrc`.
5. **CORS too strict.** CORS allowed only port 5173. When 5173 is busy, Vite moves to 5174, and the UI would have
   looked like "server down". Any `localhost` port is now allowed by default; the setting is configurable for
   production.
6. **Redis keys not namespaced.** Two environments, or parallel test databases, sharing one Redis would read each
   other's cached branches. Added `Redis:KeyPrefix` and one prefix per test database. The whole suite now also runs
   with Redis on, plus a Redis-down test.
7. **Misleading reprint.** A reprinted receipt showed *today's* due as if it were the balance after that payment. It
   is now labelled as a copy, with "today's due".
8. **Errors and odd input, found by probing the API with edge cases in the final review.**
   - Unknown routes, wrong methods and bad ids returned **empty bodies**.
   - 400 and 415 bodies were labelled `application/json`, not `problem+json`. The new test caught this.
   - `date=9999-12-31` caused a **500**.
   - Control characters in names were stored as they were.

   Now every error is problem+json with a stable `code`, report dates must be between 2000 and 2100, and names are
   cleaned. A test covers each case.
9. **Course-wise discount missing.** The brief asks for a course-wise fee, discount and payable, but the AI showed
   the discount only as a total. Rounding each course separately would not add up (3 × ৳101 at 50% gives 153 against
   a correct total of 152). Added a largest-remainder split, with the same code on the server and in the UI preview.
10. **UI defects seen in the browser.**
   - The branch dropdown text was white on white.
   - The filters stacked on top of each other.
   - When offline, the branch dropdown said "create a branch first".
   - A "try again" button appeared on 404 errors, where retrying cannot help.
   - The student table was cut off on a phone; it now shows as cards.
   - The Bangla font came from a CDN, so on a counter PC without internet the text fell back to a system font. The
     font is now bundled.
11. **Smaller code issues:**
   - A debounce hook ran a side effect during render.
   - The receipt modal was hidden when printing; fixed by rendering it through a portal.
   - `setState` was called inside `useEffect`, and `Date` was called during render (both flagged by `oxlint`).
   - The load test used the global `crypto`; it now imports `node:crypto`.

## Other problems I hit

- **Homebrew could not build PostgreSQL or Redis** on this macOS 12 machine, because of a formula error on an
  unsupported OS. I compiled both from their official source releases, after checking the checksums, and also ran
  everything in GitHub Actions on Ubuntu.
- **Ports 5432, 6379 and 8080 were already in use** by another account's services on the same computer. I ran my
  copies on 5433, 6380 and 8081 purely through environment variables, which also proved that the connections and URLs
  are configurable, as the brief requires.
- **The browser-automation extension was offline**, so the UI audit was scripted with Playwright against the
  installed Chrome. The browser's timezone was set to New York on purpose to prove Dhaka-time display.
