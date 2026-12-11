#!/usr/bin/env node
// Optional: fills an EMPTY database with realistic demo data through the public API, so every screen has
// something to show. Safe to skip — everything can be created from the UI.
//
//   node scripts/seed-demo.mjs                 # API defaults to http://localhost:8080
//   API=http://localhost:8080 node scripts/seed-demo.mjs

const API = (process.env.API ?? 'http://localhost:8080').replace(/\/$/, '')

async function post(path, body) {
  const res = await fetch(API + path, { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(body) })
  const data = await res.json().catch(() => ({}))
  if (!res.ok) throw new Error(`${path} → ${res.status}: ${data.detail ?? JSON.stringify(data)}`)
  return data
}
const get = async (path) => (await fetch(API + path)).json()

const existing = await get('/branches').catch(() => null)
if (existing === null) {
  console.error(`Cannot reach ${API}. Start the backend first.`)
  process.exit(2)
}
if (existing.length > 0) {
  console.log('Database already has branches — not seeding again.')
  process.exit(0)
}

const dhanmondi = await post('/branches', { name: 'Dhanmondi', code: 101 })
const mirpur = await post('/branches', { name: 'Mirpur', code: 102 })
const ctg = await post('/branches', { name: 'Chattogram', code: 201 })

const web = await post('/programs', {
  name: 'Web Development - Spring 2027 Batch',
  courses: [{ name: 'Frontend', fee: 12000 }, { name: 'Backend', fee: 15000 }, { name: 'Database', fee: 8000 }],
})
const ds = await post('/programs', {
  name: 'Data Science - Spring 2027 Batch',
  courses: [{ name: 'Python', fee: 10000 }, { name: 'Statistics', fee: 7000 }, { name: 'Machine Learning', fee: 18000 }],
})
const gd = await post('/programs', {
  name: 'Graphic Design - Spring 2027 Batch',
  courses: [{ name: 'Photoshop', fee: 6000 }, { name: 'Illustrator', fee: 6000 }, { name: 'Figma', fee: 5500 }],
})

const people = [
  ['Abdur Rahman', '01711000001', dhanmondi, web, [0, 1, 2], 15],
  ['Fatema Akter', '01811000002', dhanmondi, web, [0], 0],
  ['Tanvir Hasan', '01911000003', mirpur, ds, [0, 1, 2], 10],
  ['Nusrat Jahan', '01611000004', mirpur, gd, [0, 2], 17.5],
  ['Mahmudul Karim', '01511000005', ctg, web, [1, 2], 0],
  ['Sadia Islam', '01311000006', ctg, ds, [0, 1], 12.5],
  ['Rakibul Hasan', '01411000007', dhanmondi, gd, [0, 1, 2], 0],
  ['Jannatul Ferdous', '01711000008', mirpur, web, [0, 1], 20],
]

const students = []
for (const [name, mobile, branch, program, idx, discountPercent] of people) {
  students.push(await post('/students', {
    name, mobile, branchId: branch.id, programId: program.id, courseIds: idx.map((i) => program.courses[i].id), discountPercent,
  }))
}

// Payments, some at a different branch than the admission branch, one back-dated to yesterday, one reversal.
const yesterday = new Date(Date.now() - 24 * 3600 * 1000).toISOString()
await post(`/students/${students[0].id}/payments`, { branchId: dhanmondi.id, amount: 10000, receivedAt: yesterday })
await post(`/students/${students[0].id}/payments`, { branchId: dhanmondi.id, amount: 5000 })
await post(`/students/${students[1].id}/payments`, { branchId: dhanmondi.id, amount: 12000 })
await post(`/students/${students[2].id}/payments`, { branchId: mirpur.id, amount: 8000 })
const wrong = await post(`/students/${students[3].id}/payments`, { branchId: mirpur.id, amount: 9000 })
await post(`/payments/${wrong.payment.id}/reversal`, { reason: 'Typed 9000 instead of 900', branchId: mirpur.id })
await post(`/students/${students[3].id}/payments`, { branchId: mirpur.id, amount: 900 })
await post(`/students/${students[4].id}/payments`, { branchId: dhanmondi.id, amount: 3000 }) // paid at another branch
await post(`/students/${students[5].id}/payments`, { branchId: ctg.id, amount: 14875 })

console.log(`Seeded 3 branches, 3 programs, ${students.length} students and 9 payments (1 reversed) at ${API}.`)
