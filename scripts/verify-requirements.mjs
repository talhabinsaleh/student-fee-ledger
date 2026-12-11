#!/usr/bin/env node
// Acceptance check: every rule of the assignment brief, verified against a RUNNING API.
// It creates its own uniquely named branches/program/students, so it is safe on any database.
//
//   node scripts/verify-requirements.mjs                    # API defaults to http://localhost:8080
//   API=http://localhost:8080 node scripts/verify-requirements.mjs
//
// Exit code 0 = every check passed.

import { randomUUID } from 'node:crypto'

const API = (process.env.API ?? 'http://localhost:8080').replace(/\/$/, '')
const RUN = Date.now().toString(36).slice(-5)
const results = []

async function call(method, path, body, headers = {}) {
  const res = await fetch(API + path, {
    method,
    headers: { 'content-type': 'application/json', ...headers },
    body: body === undefined ? undefined : typeof body === 'string' ? body : JSON.stringify(body),
  })
  const text = await res.text()
  let data
  try { data = text ? JSON.parse(text) : undefined } catch { data = text }
  return { status: res.status, data, type: res.headers.get('content-type') ?? '' }
}

async function check(section, rule, fn) {
  try {
    const detail = await fn()
    results.push({ section, rule, ok: true, detail: detail ?? '' })
  } catch (e) {
    results.push({ section, rule, ok: false, detail: e.message })
  }
}

function expect(cond, msg) { if (!cond) throw new Error(msg) }
function status(r, s, what) { expect(r.status === s, `${what}: expected ${s}, got ${r.status} ${JSON.stringify(r.data)?.slice(0, 160)}`) }

// Dhaka calendar helpers (independent of this machine's timezone)
const dhakaDay = (d) => new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Dhaka' }).format(d)
const today = dhakaDay(new Date())
const yesterday = dhakaDay(new Date(Date.now() - 24 * 3600e3))

const health = await call('GET', '/health').catch(() => ({ status: 0 }))
if (health.status !== 200) {
  console.error(`API not reachable at ${API}/health. Start the backend first (see README).`)
  process.exit(2)
}

// ---------------- 1.4 API: setup ----------------
let A, B, program, s1
await check('1.4 #1', 'POST /branches creates a branch', async () => {
  const r = await call('POST', '/branches', { name: `Verify Dhanmondi ${RUN}` })
  status(r, 201, 'create branch'); A = r.data
  B = (await call('POST', '/branches', { name: `Verify Mirpur ${RUN}` })).data
  return `${A.name} → code ${A.code}`
})
await check('1.4 #2', 'GET /branches lists all branches', async () => {
  const r = await call('GET', '/branches'); status(r, 200, 'list')
  expect(r.data.some((b) => b.id === A.id) && r.data.some((b) => b.id === B.id), 'new branches missing')
  return `${r.data.length} branches`
})
await check('1.4 #3', 'POST /programs creates a program with its courses', async () => {
  const r = await call('POST', '/programs', {
    name: `Web Development - Spring 2027 Batch ${RUN}`,
    courses: [{ name: 'Frontend', fee: 300 }, { name: 'Backend', fee: 200 }, { name: 'Database', fee: 100 }],
  })
  status(r, 201, 'create program'); program = r.data
  expect(program.courses.length === 3, 'courses not returned')
  return `${program.courses.length} courses`
})
await check('1.4 #4', 'GET /programs returns courses with current fee', async () => {
  const r = await call('GET', '/programs'); status(r, 200, 'list')
  const p = r.data.find((x) => x.id === program.id)
  expect(p && p.courses.find((c) => c.name === 'Frontend').fee === 300, 'fee missing')
})
await check('1.4 #6', 'POST /students admits with course-wise fee, discount and payable', async () => {
  const r = await call('POST', '/students', {
    name: `Rahim ${RUN}`, mobile: '01712345678', branchId: A.id, programId: program.id,
    courseIds: [program.courses[0].id, program.courses[1].id], discountPercent: 17.5,
  })
  status(r, 201, 'admit'); s1 = r.data
  expect(s1.courses.length === 2 && s1.courses[0].fee === 300, 'course-wise fee missing')
  return `fee ${s1.totalFee}, discount ${s1.discountAmount}, payable ${s1.totalPayable}`
})

// ---------------- 1.5 money rules ----------------
await check('1.5 হিসাব', 'Discount = round(total × % ÷ 100), exact .5 goes UP (500 × 17.5% = 87.5 → 88)', async () => {
  expect(s1.totalFee === 500 && s1.discountAmount === 88 && s1.totalPayable === 412, JSON.stringify(s1).slice(0, 200))
  return '87.5 → 88, payable 412'
})
await check('1.3 ভর্তি', 'Course-wise discount and payable are shown and add up exactly to the totals', async () => {
  const d = s1.courses.reduce((a, c) => a + c.discount, 0), p = s1.courses.reduce((a, c) => a + c.payable, 0)
  expect(d === s1.discountAmount && p === s1.totalPayable && s1.courses.every((c) => c.payable === c.fee - c.discount), JSON.stringify(s1.courses))
  return s1.courses.map((c) => `${c.name} ${c.fee}−${c.discount}=${c.payable}`).join(', ')
})
for (const [pct, ok] of [[0, true], [100, true], [15.55, true], [15.555, false], [-1, false], [100.01, false]]) {
  await check('1.5 হিসাব', `discountPercent ${pct} → ${ok ? 'accepted' : '422'} (0–100, ≤ 2 decimals)`, async () => {
    const r = await call('POST', '/students', {
      name: `Pct ${pct} ${RUN}`, mobile: '01811111111', branchId: A.id, programId: program.id,
      courseIds: [program.courses[2].id], discountPercent: pct,
    })
    status(r, ok ? 201 : 422, `discount ${pct}`)
  })
}
await check('1.5 হিসাব', 'Money is whole taka: amount 100.5 → 422', async () => {
  status(await call('POST', `/students/${s1.id}/payments`, { branchId: A.id, amount: 100.5 }), 422, 'fractional amount')
})
await check('1.4 #5 + 1.5', 'PATCH /courses/{id} changes the fee; already-admitted students are NOT affected', async () => {
  const r = await call('PATCH', `/courses/${program.courses[0].id}`, { fee: 1000 }); status(r, 200, 'patch fee')
  const s = (await call('GET', `/students/${s1.id}`)).data
  expect(s.totalPayable === 412 && s.courses.find((c) => c.name === 'Frontend').fee === 300, 'old student changed!')
  const cat = (await call('GET', '/programs')).data.find((x) => x.id === program.id)
  expect(cat.courses[0].fee === 1000, 'catalogue not updated')
  return 'catalogue 300 → 1000, student still 300 / payable 412'
})

// ---------------- payments, due, receipts ----------------
let p1
await check('1.4 #9', 'POST /students/{id}/payments takes money and returns a receipt', async () => {
  const r = await call('POST', `/students/${s1.id}/payments`, { branchId: A.id, amount: 200 })
  status(r, 201, 'pay'); p1 = r.data.payment
  return `receipt ${p1.receiptNo}, due now ${r.data.due}`
})
await check('1.5 হিসাব', 'Paying more than the due → 422', async () => {
  const r = await call('POST', `/students/${s1.id}/payments`, { branchId: A.id, amount: 213 })
  status(r, 422, 'over-due'); return `${r.data.code}: ${r.data.detail}`
})
await check('1.5 হিসাব', 'Many cashiers at once on one student still cannot exceed the due (40 parallel × 50 on due 212)', async () => {
  const rs = await Promise.all(Array.from({ length: 40 }, () => call('POST', `/students/${s1.id}/payments`, { branchId: A.id, amount: 50 })))
  const ok = rs.filter((r) => r.status === 201).length
  const s = (await call('GET', `/students/${s1.id}`)).data
  expect(ok === 4 && s.due === 12 && rs.every((r) => [201, 422].includes(r.status)), `ok=${ok} due=${s.due}`)
  return `4 accepted, 36 × 422, due 12`
})
await check('1.5 RECEIPT', 'Receipt is 10 digits, starts with the branch code, sequential, no gaps after failures', async () => {
  const s = (await call('GET', `/students/${s1.id}`)).data
  const nos = s.payments.filter((p) => p.branch.id === A.id).map((p) => p.receiptNo).sort()
  expect(nos.every((n) => /^\d{10}$/.test(n) && n.startsWith(String(A.code))), 'bad format')
  expect(nos.every((n, i) => Number(n.slice(3)) === i + 1), `not 1..N: ${nos.join(',')}`)
  return `${nos[0]} … ${nos.at(-1)} (${nos.length} receipts, 37 failed attempts burned none)`
})
await check('1.5 RECEIPT', 'Receipt series is per branch (another branch starts at its own 0000001)', async () => {
  const s2 = (await call('POST', '/students', { name: `Karim ${RUN}`, mobile: '01922222222', branchId: B.id, programId: program.id, courseIds: [program.courses[1].id] })).data
  const r = await call('POST', `/students/${s2.id}/payments`, { branchId: B.id, amount: 50 })
  status(r, 201, 'pay B'); expect(r.data.payment.receiptNo === `${B.code}0000001`, r.data.payment.receiptNo)
  return r.data.payment.receiptNo
})

// ---------------- reversal ----------------
await check('1.4 #10', 'POST /payments/{id}/reversal reverses with a reason; due goes back up', async () => {
  const before = (await call('GET', `/students/${s1.id}`)).data.due
  const r = await call('POST', `/payments/${p1.id}/reversal`, { reason: 'Wrong student', branchId: A.id })
  status(r, 201, 'reverse'); expect(r.data.due === before + p1.amount, 'due not restored')
  return `due ${before} → ${r.data.due}`
})
await check('1.5 REVERSE', 'Reversing the same payment again → 409', async () => {
  status(await call('POST', `/payments/${p1.id}/reversal`, { reason: 'again' }), 409, 'second reversal')
})
await check('1.5 REVERSE', 'Reversal needs a reason (empty → 422)', async () => {
  const p = (await call('POST', `/students/${s1.id}/payments`, { branchId: A.id, amount: 1 })).data.payment
  status(await call('POST', `/payments/${p.id}/reversal`, { reason: '  ' }), 422, 'empty reason')
})
await check('1.5 REVERSE', 'A reversed receipt number is never reused (next payment continues the sequence)', async () => {
  const s = (await call('GET', `/students/${s1.id}`)).data
  const max = Math.max(...s.payments.filter((p) => p.branch.id === A.id).map((p) => Number(p.receiptNo.slice(3))))
  const r = await call('POST', `/students/${s1.id}/payments`, { branchId: A.id, amount: 1 })
  expect(Number(r.data.payment.receiptNo.slice(3)) === max + 1 && r.data.payment.receiptNo !== p1.receiptNo, 'reused/gap')
  return `${p1.receiptNo} stays reversed; next is ${r.data.payment.receiptNo}`
})
await check('1.5 REVERSE', 'Payments cannot be deleted or edited through the API', async () => {
  for (const m of ['DELETE', 'PUT', 'PATCH']) {
    const r = await call(m, `/payments/${p1.id}`, m === 'DELETE' ? undefined : { amount: 1 })
    expect(r.status === 404 || r.status === 405, `${m} returned ${r.status}`)
  }
  return 'DELETE/PUT/PATCH → 404/405 (and DB triggers block it underneath)'
})
await check('1.5 হিসাব', 'due = payable − Σ(non-reversed payments)', async () => {
  const s = (await call('GET', `/students/${s1.id}`)).data
  const live = s.payments.filter((p) => !p.isReversed).reduce((a, p) => a + p.amount, 0)
  expect(s.totalPaid === live && s.due === s.totalPayable - live, JSON.stringify({ paid: s.totalPaid, live, due: s.due }))
  return `payable ${s.totalPayable} − paid ${live} = due ${s.due}`
})

// ---------------- time & report ----------------
let back
await check('1.5 সময়', 'receivedAt in the future → 422', async () => {
  const future = new Date(Date.now() + 5 * 60e3).toISOString()
  status(await call('POST', `/students/${s1.id}/payments`, { branchId: A.id, amount: 1, receivedAt: future }), 422, 'future')
})
await check('1.5 সময়', 'Back-dated receivedAt is counted on ITS Dhaka day (yesterday 23:59 +06:00)', async () => {
  const s3 = (await call('POST', '/students', { name: `Back ${RUN}`, mobile: '01633333333', branchId: A.id, programId: program.id, courseIds: [program.courses[1].id] })).data
  back = (await call('POST', `/students/${s3.id}/payments`, { branchId: A.id, amount: 40, receivedAt: `${yesterday}T23:59:00+06:00` })).data.payment
  const y = (await call('GET', `/branches/${A.id}/collections?date=${yesterday}`)).data
  const t = (await call('GET', `/branches/${A.id}/collections?date=${today}`)).data
  expect(y.payments.some((p) => p.paymentId === back.id), 'not on yesterday')
  expect(!t.payments.some((p) => p.paymentId === back.id), 'leaked into today')
  return `listed on ${yesterday}, flagged enteredLater=${y.payments.find((p) => p.paymentId === back.id).enteredLater}`
})
await check('1.4 #11 + 1.5', 'Reversal counts on the day it is made, under the ORIGINAL branch; the earlier day does not change', async () => {
  const before = (await call('GET', `/branches/${A.id}/collections?date=${yesterday}`)).data.totals
  // reversed TODAY by a cashier of branch B
  status(await call('POST', `/payments/${back.id}/reversal`, { reason: 'verify', branchId: B.id }), 201, 'reverse')
  const after = (await call('GET', `/branches/${A.id}/collections?date=${yesterday}`)).data.totals
  const t = (await call('GET', `/branches/${A.id}/collections?date=${today}`)).data
  const tb = (await call('GET', `/branches/${B.id}/collections?date=${today}`)).data
  expect(JSON.stringify(before) === JSON.stringify(after), 'yesterday changed')
  expect(t.reversals.some((r) => r.paymentId === back.id), 'not on today under A')
  expect(!tb.reversals.some((r) => r.paymentId === back.id), 'counted under the reversing branch')
  return `${yesterday} unchanged (net ${after.netCollection}); reversal on ${today} under ${A.name}`
})
await check('1.5 সময়', 'Report date is a Dhaka day; bad date → 422; unknown branch → 404', async () => {
  status(await call('GET', `/branches/${A.id}/collections?date=12-12-2026`), 422, 'bad date')
  status(await call('GET', `/branches/999999/collections?date=${today}`), 404, 'unknown branch')
  const r = (await call('GET', `/branches/${A.id}/collections?date=${today}`)).data
  expect(r.timeZone.includes('Asia/Dhaka'), r.timeZone)
  return r.timeZone
})

// ---------------- concurrency & UI double click ----------------
await check('1.5 UI', 'Double click (same Idempotency-Key) creates ONE payment', async () => {
  const s4 = (await call('POST', '/students', { name: `Dbl ${RUN}`, mobile: '01544444444', branchId: A.id, programId: program.id, courseIds: [program.courses[1].id] })).data
  const key = randomUUID()
  const rs = await Promise.all(Array.from({ length: 10 }, () => call('POST', `/students/${s4.id}/payments`, { branchId: A.id, amount: 70 }, { 'Idempotency-Key': key })))
  const s = (await call('GET', `/students/${s4.id}`)).data
  expect(s.payments.length === 1 && new Set(rs.map((r) => r.data.payment.receiptNo)).size === 1, `${s.payments.length} payments`)
  return '10 clicks → 1 receipt'
})
await check('1.5 সমান্তরাল', 'Payments and reversals racing on one student keep the ledger consistent', async () => {
  const s5 = (await call('POST', '/students', { name: `Race ${RUN}`, mobile: '01355555555', branchId: A.id, programId: program.id, courseIds: [program.courses[0].id] })).data // 1000
  const ps = []
  for (let i = 0; i < 5; i++) ps.push((await call('POST', `/students/${s5.id}/payments`, { branchId: A.id, amount: 100 })).data.payment)
  await Promise.all([
    ...ps.map((p) => call('POST', `/payments/${p.id}/reversal`, { reason: 'race' })),
    ...Array.from({ length: 15 }, () => call('POST', `/students/${s5.id}/payments`, { branchId: B.id, amount: 100 })),
  ])
  const s = (await call('GET', `/students/${s5.id}`)).data
  const live = s.payments.filter((p) => !p.isReversed).reduce((a, p) => a + p.amount, 0)
  expect(s.totalPaid === live && s.due >= 0 && s.due === s.totalPayable - live, JSON.stringify({ paid: s.totalPaid, live, due: s.due }))
  return `paid ${live}, due ${s.due}, ${s.payments.filter((p) => p.isReversed).length} reversed`
})

// ---------------- list / detail / errors / bonus ----------------
await check('1.4 #7', 'GET /students shows program, payable, paid, due; search by name and by mobile', async () => {
  const byName = (await call('GET', `/students?search=${encodeURIComponent('Rahim ' + RUN)}`)).data
  const byMobile = (await call('GET', `/students?search=01712345678&programId=${program.id}`)).data
  const row = byName.items[0]
  expect(row && row.program && 'totalPayable' in row && 'totalPaid' in row && 'due' in row, 'fields missing')
  expect(byMobile.items.some((x) => x.id === s1.id), 'mobile search failed')
  return `name → ${byName.items.length}, mobile → ${byMobile.items.length}`
})
await check('1.4 #8', 'GET /students/{id}: course-wise fee, discount, payable, paid, due, payments + reversals', async () => {
  const s = (await call('GET', `/students/${s1.id}`)).data
  expect(s.courses.length && 'discountAmount' in s && s.payments.some((p) => p.reversal?.reason === 'Wrong student'), 'incomplete')
  return `${s.payments.length} payments, ${s.payments.filter((p) => p.isReversed).length} reversed`
})
await check('1.5 UI', 'Errors are clear problem+json (status, code, detail) — e.g. unknown student → 404', async () => {
  const r = await call('GET', '/students/99999999')
  status(r, 404, 'unknown'); expect(r.type.includes('problem+json') && r.data.code && r.data.detail, 'not problem+json')
  const bad = await call('POST', `/students/${s1.id}/payments`, '{"branchId": 1, "amount": ')
  status(bad, 400, 'broken JSON')
  return `${r.data.code}: ${r.data.detail}`
})
await check('1.5 UI', 'Even framework errors (unknown route, wrong method, wrong content type) are problem+json with a code', async () => {
  const cases = [['GET', '/no-such-route', 404], ['DELETE', '/branches', 405]]
  for (const [m, path, st] of cases) {
    const r = await call(m, path); status(r, st, `${m} ${path}`)
    expect(r.type.includes('problem+json') && r.data?.code, `${m} ${path} body: ${JSON.stringify(r.data)}`)
  }
  const r = await fetch(API + '/branches', { method: 'POST', headers: { 'content-type': 'text/plain' }, body: 'x' })
  expect(r.status === 415 && (r.headers.get('content-type') ?? '').includes('problem+json'), `415 → ${r.status}`)
  return '404 / 405 / 415 all carry code + detail'
})
await check('1.6 Bonus', 'GET /branches/{id}/dues: total due of the branch, split by program', async () => {
  const r = await call('GET', `/branches/${A.id}/dues`); status(r, 200, 'dues')
  const line = r.data.programs.find((p) => p.programId === program.id)
  expect(line && line.totalDue === line.totalPayable - line.totalPaid, 'bad totals')
  return `${r.data.studentCount} students, total due ${r.data.totalDue}`
})

// ---------------- report ----------------
const pass = results.filter((r) => r.ok).length
const w = Math.max(...results.map((r) => r.rule.length))
console.log(`\nAssignment acceptance check → ${API}\n`)
for (const r of results) console.log(`${r.ok ? '✅' : '❌'} ${r.section.padEnd(14)} ${r.rule.padEnd(w)}  ${r.detail}`)
console.log(`\n${pass}/${results.length} checks passed.`)
process.exit(pass === results.length ? 0 : 1)
