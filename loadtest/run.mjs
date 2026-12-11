#!/usr/bin/env node
// Load + correctness test for the Fee Ledger API. Plain Node 18+ (built-in fetch), no dependencies.
//
//   node loadtest/run.mjs                          # defaults: http://localhost:8080, 50 concurrent cashiers, 30 s
//   API=http://localhost:8080 CONCURRENCY=100 DURATION=60 STUDENTS=2000 node loadtest/run.mjs
//
// Phases
//   1. Setup      – creates 3 fresh branches, a program and STUDENTS students (unique names, so reruns never clash).
//   2. Throughput – CONCURRENCY workers take small payments for random students across the 3 branches for DURATION s.
//   3. Contention – 300 simultaneous requests try to pay the SAME student 1,000 each against a due of 35,000.
//   4. Double-click – 20 simultaneous requests with ONE Idempotency-Key.
//   5. Reversal race – 20 simultaneous reversals of one payment.
//   6. Verification – re-reads everything through the API and checks the invariants:
//        * no student paid more than payable; paid = sum of non-reversed payments; due = payable − paid
//        * per branch, receipt numbers are 1..N with no gap and no duplicate, and carry the branch code
//        * exactly 35 of the 300 contention payments succeeded; exactly 1 double-click payment; exactly 1 reversal

import { randomUUID } from 'node:crypto'

const API = (process.env.API ?? 'http://localhost:8080').replace(/\/$/, '')
const CONCURRENCY = Number(process.env.CONCURRENCY ?? 50)
const DURATION = Number(process.env.DURATION ?? 30)
const STUDENTS = Number(process.env.STUDENTS ?? 1000)
const RUN = Date.now().toString(36)

const sleep = (ms) => new Promise((r) => setTimeout(r, ms))

async function call(method, path, body, headers = {}) {
  const t0 = performance.now()
  let res
  try {
    res = await fetch(API + path, {
      method,
      headers: { 'content-type': 'application/json', ...headers },
      body: body === undefined ? undefined : JSON.stringify(body),
    })
  } catch (e) {
    return { status: 0, ms: performance.now() - t0, data: { error: String(e) } }
  }
  const text = await res.text()
  const ms = performance.now() - t0
  let data
  try { data = text ? JSON.parse(text) : undefined } catch { data = text }
  return { status: res.status, ms, data }
}

async function must(method, path, body, headers) {
  const r = await call(method, path, body, headers)
  if (r.status < 200 || r.status >= 300) throw new Error(`${method} ${path} → ${r.status} ${JSON.stringify(r.data)}`)
  return r.data
}

function pct(sorted, p) {
  if (!sorted.length) return 0
  return sorted[Math.min(sorted.length - 1, Math.floor((p / 100) * sorted.length))]
}

function summarize(name, results, seconds) {
  const ms = results.map((r) => r.ms).sort((a, b) => a - b)
  const byStatus = {}
  for (const r of results) byStatus[r.status] = (byStatus[r.status] ?? 0) + 1
  return {
    phase: name,
    requests: results.length,
    rps: seconds ? +(results.length / seconds).toFixed(1) : undefined,
    p50_ms: +pct(ms, 50).toFixed(1),
    p95_ms: +pct(ms, 95).toFixed(1),
    p99_ms: +pct(ms, 99).toFixed(1),
    max_ms: +(ms.at(-1) ?? 0).toFixed(1),
    statuses: byStatus,
  }
}

const uuid = () => randomUUID()
const randomMobile = () => '01' + (3 + Math.floor(Math.random() * 7)) + String(Math.floor(Math.random() * 1e8)).padStart(8, '0')

async function main() {
  const health = await call('GET', '/health')
  if (health.status !== 200) {
    console.error(`API not reachable at ${API} (/health → ${health.status}). Start the backend first.`)
    process.exit(2)
  }
  console.log(`Fee Ledger load test → ${API}  (concurrency ${CONCURRENCY}, ${DURATION}s, ${STUDENTS} students, run ${RUN})\n`)

  // ---------- 1. setup ----------
  const branches = []
  for (const n of ['Load A', 'Load B', 'Load C']) branches.push(await must('POST', '/branches', { name: `${n} ${RUN}` }))
  const program = await must('POST', '/programs', {
    name: `Load Test Program ${RUN}`,
    courses: [{ name: 'Frontend', fee: 12000 }, { name: 'Backend', fee: 15000 }, { name: 'Database', fee: 8000 }],
  })
  const courseIds = program.courses.map((c) => c.id)

  const students = []
  const admitQueue = Array.from({ length: STUDENTS }, (_, i) => i)
  const admitResults = []
  const tAdmit = performance.now()
  await Promise.all(Array.from({ length: Math.min(CONCURRENCY, 50) }, async () => {
    while (admitQueue.length) {
      const i = admitQueue.pop()
      const r = await call('POST', '/students', {
        name: `Load Student ${RUN}-${i}`,
        mobile: randomMobile(),
        branchId: branches[i % 3].id,
        programId: program.id,
        courseIds,
        discountPercent: [0, 10, 15, 17.5][i % 4],
      }, { 'Idempotency-Key': uuid() })
      admitResults.push(r)
      if (r.status === 201) students.push(r.data)
    }
  }))
  const admitSummary = summarize('admissions', admitResults, (performance.now() - tAdmit) / 1000)

  // ---------- 2. throughput ----------
  const payResults = []
  const deadline = performance.now() + DURATION * 1000
  const tPay = performance.now()
  await Promise.all(Array.from({ length: CONCURRENCY }, async (_, w) => {
    while (performance.now() < deadline) {
      const s = students[Math.floor(Math.random() * students.length)]
      const branch = branches[(w + payResults.length) % 3]
      const amount = 100 + Math.floor(Math.random() * 1900)
      payResults.push(await call('POST', `/students/${s.id}/payments`, { branchId: branch.id, amount }, { 'Idempotency-Key': uuid() }))
    }
  }))
  const paySummary = summarize('payments (random students)', payResults, (performance.now() - tPay) / 1000)

  // reads under the same load profile, briefly
  const readResults = []
  const readDeadline = performance.now() + 5000
  const tRead = performance.now()
  await Promise.all(Array.from({ length: CONCURRENCY }, async (_, w) => {
    while (performance.now() < readDeadline) {
      const s = students[Math.floor(Math.random() * students.length)]
      readResults.push(await call('GET', w % 3 === 0 ? `/students?search=${encodeURIComponent('Load Student')}&pageSize=25` : w % 3 === 1 ? `/students/${s.id}` : `/branches/${branches[w % 3].id}/collections`))
    }
  }))
  const readSummary = summarize('reads (list/detail/report)', readResults, (performance.now() - tRead) / 1000)

  // ---------- 3. contention on ONE student ----------
  const hot = await must('POST', '/students', {
    name: `Hot Student ${RUN}`, mobile: randomMobile(), branchId: branches[0].id, programId: program.id,
    courseIds: [courseIds[1], courseIds[2]], discountPercent: 0,
  }) // payable 23,000 — used for the double-click and reversal phases
  const hot2 = await must('POST', '/students', {
    name: `Hot Student 2 ${RUN}`, mobile: randomMobile(), branchId: branches[0].id, programId: program.id,
    courseIds, discountPercent: 0,
  }) // payable 35,000 — the contention target
  const hotDue = hot2.totalPayable
  const expectedHotOk = Math.floor(hotDue / 1000)
  const tHot = performance.now()
  const hotResults = await Promise.all(Array.from({ length: 300 }, (_, i) =>
    call('POST', `/students/${hot2.id}/payments`, { branchId: branches[i % 3].id, amount: 1000 }, { 'Idempotency-Key': uuid() })))
  const hotSummary = summarize(`contention: 300 × ৳1,000 on one student (due ৳${hotDue})`, hotResults, (performance.now() - tHot) / 1000)

  // ---------- 4. double click ----------
  const key = uuid()
  const dbl = await Promise.all(Array.from({ length: 20 }, () =>
    call('POST', `/students/${hot.id}/payments`, { branchId: branches[1].id, amount: 777 }, { 'Idempotency-Key': key })))
  const dblSummary = summarize('double-click: 20 × same Idempotency-Key', dbl)

  // ---------- 5. reversal race ----------
  const target = await must('POST', `/students/${hot.id}/payments`, { branchId: branches[2].id, amount: 500 })
  const rev = await Promise.all(Array.from({ length: 20 }, (_, i) =>
    call('POST', `/payments/${target.payment.id}/reversal`, { reason: `load test race ${i}`, branchId: branches[2].id })))
  const revSummary = summarize('reversal race: 20 × reverse one payment', rev)

  // ---------- 6. verification ----------
  const failures = []
  const check = (ok, msg) => { if (!ok) failures.push(msg) }

  const hotOk = hotResults.filter((r) => r.status === 201).length
  check(hotOk === expectedHotOk, `contention: expected ${expectedHotOk} successes, got ${hotOk}`)
  check(hotResults.every((r) => r.status === 201 || r.status === 422 || r.status === 409),
    `contention: unexpected statuses ${JSON.stringify(hotSummary.statuses)}`)
  const dblReceipts = new Set(dbl.filter((r) => r.status < 300).map((r) => r.data.payment.receiptNo))
  check(dblReceipts.size === 1, `double-click produced ${dblReceipts.size} receipts`)
  check(rev.filter((r) => r.status === 201).length === 1 && rev.filter((r) => r.status === 409).length === 19,
    `reversal race: ${JSON.stringify(revSummary.statuses)}`)

  const all = [...students, hot, hot2]
  const payments = []
  for (let i = 0; i < all.length; i += 25) {
    const batch = await Promise.all(all.slice(i, i + 25).map((s) => must('GET', `/students/${s.id}`)))
    for (const d of batch) {
      const live = d.payments.filter((p) => !p.isReversed).reduce((a, p) => a + p.amount, 0)
      check(d.totalPaid === live, `student ${d.id}: totalPaid ${d.totalPaid} ≠ sum of live payments ${live}`)
      check(d.due === d.totalPayable - d.totalPaid, `student ${d.id}: due mismatch`)
      check(d.due >= 0, `student ${d.id}: negative due ${d.due}`)
      payments.push(...d.payments)
    }
  }
  for (const b of branches) {
    const mine = payments.filter((p) => p.branch.id === b.id).map((p) => p.receiptNo).sort()
    const seqs = mine.map((r) => Number(r.slice(3)))
    check(mine.every((r) => r.length === 10 && r.startsWith(String(b.code))), `branch ${b.code}: receipt without branch prefix`)
    check(new Set(mine).size === mine.length, `branch ${b.code}: duplicate receipt numbers`)
    check(seqs.every((s, i) => s === i + 1), `branch ${b.code}: receipt sequence has gaps (${seqs.length} receipts, last ${seqs.at(-1)})`)
  }

  const summary = [admitSummary, paySummary, readSummary, hotSummary, dblSummary, revSummary]
  console.table(summary.map(({ statuses, ...rest }) => ({ ...rest, statuses: JSON.stringify(statuses) })))
  const totalReceipts = payments.length
  console.log(`\nVerified ${all.length} students and ${totalReceipts} receipts across ${branches.length} branches.`)
  if (failures.length) {
    console.log(`\n❌ ${failures.length} invariant violation(s):`)
    for (const f of failures.slice(0, 30)) console.log('  - ' + f)
  } else {
    console.log('✅ All invariants hold: no over-collection, balances consistent, receipts gapless & unique per branch,')
    console.log('   exactly one payment per idempotency key, exactly one reversal per payment.')
  }

  const fs = await import('node:fs')
  const path = await import('node:path')
  const out = path.join(path.dirname(new URL(import.meta.url).pathname), 'results', `run-${RUN}.json`)
  fs.mkdirSync(path.dirname(out), { recursive: true })
  fs.writeFileSync(out, JSON.stringify({ api: API, concurrency: CONCURRENCY, durationSeconds: DURATION, students: STUDENTS, summary, failures }, null, 2))
  console.log(`\nRaw results: ${out}`)
  await sleep(10)
  process.exit(failures.length ? 1 : 0)
}

main().catch((e) => {
  console.error(e)
  process.exit(1)
})
