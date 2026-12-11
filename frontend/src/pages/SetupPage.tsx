import { useState, type FormEvent } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { api } from '../api/client'
import type { Branch, Course, CourseWithHistory, FeeChange, Program } from '../api/types'
import { Empty, ErrorBox, FieldError, Money, Spinner } from '../components/ui'
import { useBranch, useBranchesQuery, useProgramsQuery } from '../lib/queries'
import { formatDateTime } from '../lib/format'
import { useSubmitOnce } from '../lib/useSubmitOnce'

export function SetupPage() {
  return (
    <div className="page">
      <div className="page-head">
        <h1>সেটআপ</h1>
        <p className="muted">ব্রাঞ্চ, প্রোগ্রাম ও কোর্স তৈরি করুন এবং কোর্সের ফি বদলান। ফি বদলালে আগে ভর্তি হওয়া শিক্ষার্থীদের হিসাব বদলায় না।</p>
      </div>
      <div className="grid-2">
        <BranchSection />
        <CreateProgramSection />
      </div>
      <ProgramList />
    </div>
  )
}

function BranchSection() {
  const qc = useQueryClient()
  const q = useBranchesQuery()
  const { branch: current, setBranchId } = useBranch()
  const [name, setName] = useState('')
  const [code, setCode] = useState('')
  const [local, setLocal] = useState<Record<string, string>>({})
  const submit = useSubmitOnce()

  async function onSubmit(e: FormEvent) {
    e.preventDefault()
    const errs: Record<string, string> = {}
    if (!name.trim()) errs.name = 'ব্রাঞ্চের নাম লিখুন।'
    if (code && !/^[1-9]\d{2}$/.test(code)) errs.code = 'কোড ৩ অঙ্কের সংখ্যা (১০১–৯৯৯) হতে হবে, অথবা খালি রাখুন।'
    else if (code && Number(code) < 101) errs.code = 'কোড ১০১ থেকে ৯৯৯ এর মধ্যে হতে হবে।'
    setLocal(errs)
    if (Object.keys(errs).length) return
    const created = await submit.run(() => api.post<Branch>('/branches', { name: name.trim(), code: code ? Number(code) : null }))
    if (created) {
      setName('')
      setCode('')
      await qc.invalidateQueries({ queryKey: ['branches'] })
      if (!current) setBranchId(created.id)
    }
  }

  return (
    <section className="card">
      <h2>ব্রাঞ্চ</h2>
      <form onSubmit={onSubmit} className="form" noValidate>
        <div className="row">
          <label className="grow">
            নাম
            <input value={name} onChange={(e) => setName(e.target.value)} placeholder="যেমন: Dhanmondi" maxLength={100} />
            <FieldError error={submit.error} field="name" local={local.name} />
          </label>
          <label style={{ width: 150 }}>
            কোড (ঐচ্ছিক)
            <input value={code} onChange={(e) => setCode(e.target.value.replace(/\D/g, '').slice(0, 3))} placeholder="অটো" inputMode="numeric" />
            <FieldError error={submit.error} field="code" local={local.code} />
          </label>
        </div>
        <p className="hint">কোডটি এই ব্রাঞ্চের প্রতিটি রসিদ নম্বরের প্রথম ৩ অঙ্ক হবে। যেমন কোড 101 → রসিদ 1010000001, 1010000002 …</p>
        <ErrorBox error={submit.error?.code === 'validation_failed' ? null : submit.error} />
        <button className="btn btn-primary" disabled={submit.pending}>{submit.pending ? 'সেভ হচ্ছে…' : 'ব্রাঞ্চ তৈরি করুন'}</button>
      </form>

      <div className="divider" />
      {q.isLoading ? <Spinner /> : q.error ? <ErrorBox error={q.error} onRetry={() => q.refetch()} /> : (q.data ?? []).length === 0 ? (
        <Empty>এখনো কোনো ব্রাঞ্চ নেই।</Empty>
      ) : (
        <table className="table compact">
          <thead><tr><th>কোড</th><th>নাম</th><th>তৈরি</th></tr></thead>
          <tbody>
            {q.data!.map((b) => (
              <tr key={b.id}>
                <td><span className="badge">{b.code}</span></td>
                <td>{b.name} {current?.id === b.id && <span className="badge badge-good">আমার ব্রাঞ্চ</span>}</td>
                <td className="muted small">{formatDateTime(b.createdAt)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </section>
  )
}

interface CourseRow { key: number; name: string; fee: string }
let rowKey = 1

function CreateProgramSection() {
  const qc = useQueryClient()
  const [name, setName] = useState('')
  const [rows, setRows] = useState<CourseRow[]>([
    { key: rowKey++, name: 'Frontend', fee: '' },
    { key: rowKey++, name: 'Backend', fee: '' },
    { key: rowKey++, name: 'Database', fee: '' },
  ])
  const [local, setLocal] = useState<Record<string, string>>({})
  const submit = useSubmitOnce()

  const update = (key: number, patch: Partial<CourseRow>) => setRows((r) => r.map((x) => (x.key === key ? { ...x, ...patch } : x)))

  async function onSubmit(e: FormEvent) {
    e.preventDefault()
    const errs: Record<string, string> = {}
    if (!name.trim()) errs.name = 'প্রোগ্রামের নাম লিখুন।'
    const filled = rows.filter((r) => r.name.trim() || r.fee)
    if (filled.length === 0) errs.courses = 'অন্তত একটি কোর্স দিন।'
    const seen = new Set<string>()
    filled.forEach((r) => {
      if (!r.name.trim()) errs[`c${r.key}`] = 'কোর্সের নাম লিখুন।'
      else if (seen.has(r.name.trim().toLowerCase())) errs[`c${r.key}`] = 'একই কোর্স দুইবার দেওয়া হয়েছে।'
      seen.add(r.name.trim().toLowerCase())
      if (r.fee === '' || !/^\d+$/.test(r.fee)) errs[`f${r.key}`] = 'ফি পূর্ণ টাকায় লিখুন (যেমন 12000)।'
    })
    setLocal(errs)
    if (Object.keys(errs).length) return
    const created = await submit.run(() =>
      api.post<Program>('/programs', { name: name.trim(), courses: filled.map((r) => ({ name: r.name.trim(), fee: Number(r.fee) })) }),
    )
    if (created) {
      setName('')
      setRows([{ key: rowKey++, name: '', fee: '' }])
      await qc.invalidateQueries({ queryKey: ['programs'] })
    }
  }

  return (
    <section className="card">
      <h2>নতুন প্রোগ্রাম (কোর্সসহ)</h2>
      <form onSubmit={onSubmit} className="form" noValidate>
        <label>
          প্রোগ্রামের নাম
          <input value={name} onChange={(e) => setName(e.target.value)} placeholder="যেমন: Web Development - Spring 2027 Batch" maxLength={150} />
          <FieldError error={submit.error} field="name" local={local.name} />
        </label>
        <div className="course-rows">
          <div className="course-row course-row-head"><span>কোর্স</span><span>ফি (৳)</span><span /></div>
          {rows.map((r) => (
            <div key={r.key}>
              <div className="course-row">
                <input value={r.name} onChange={(e) => update(r.key, { name: e.target.value })} placeholder="কোর্সের নাম" maxLength={100} aria-label="Course name" />
                <input value={r.fee} onChange={(e) => update(r.key, { fee: e.target.value.replace(/\D/g, '') })} placeholder="0" inputMode="numeric" aria-label="Course fee" />
                <button type="button" className="icon-btn" onClick={() => setRows((x) => x.filter((y) => y.key !== r.key))} disabled={rows.length === 1} aria-label="Remove course">×</button>
              </div>
              <FieldError local={local[`c${r.key}`] ?? local[`f${r.key}`]} />
            </div>
          ))}
          <FieldError local={local.courses} />
          <button type="button" className="btn btn-ghost btn-small" onClick={() => setRows((x) => [...x, { key: rowKey++, name: '', fee: '' }])}>
            + আরেকটি কোর্স
          </button>
        </div>
        <ErrorBox error={submit.error} />
        <button className="btn btn-primary" disabled={submit.pending}>{submit.pending ? 'সেভ হচ্ছে…' : 'প্রোগ্রাম তৈরি করুন'}</button>
      </form>
    </section>
  )
}

function ProgramList() {
  const q = useProgramsQuery()
  return (
    <section className="card">
      <h2>প্রোগ্রাম ও কোর্সের বর্তমান ফি</h2>
      {q.isLoading ? <Spinner /> : q.error ? <ErrorBox error={q.error} onRetry={() => q.refetch()} /> : (q.data ?? []).length === 0 ? (
        <Empty>এখনো কোনো প্রোগ্রাম নেই। উপরের ফর্ম থেকে তৈরি করুন।</Empty>
      ) : (
        <div className="program-list">
          {q.data!.map((p) => (
            <div key={p.id} className="program">
              <div className="program-head">
                <strong>{p.name}</strong>
                <span className="muted small">মোট বর্তমান ফি: <Money value={p.courses.reduce((s, c) => s + c.fee, 0)} /></span>
              </div>
              <table className="table compact">
                <thead><tr><th>কোর্স</th><th className="num">বর্তমান ফি</th><th>শেষ পরিবর্তন</th><th /></tr></thead>
                <tbody>{p.courses.map((c) => <CourseFeeRow key={c.id} course={c} />)}</tbody>
              </table>
            </div>
          ))}
        </div>
      )}
    </section>
  )
}

function CourseFeeRow({ course }: { course: Course }) {
  const qc = useQueryClient()
  const [editing, setEditing] = useState(false)
  const [fee, setFee] = useState(String(course.fee))
  const [history, setHistory] = useState<FeeChange[] | null>(null)
  const submit = useSubmitOnce()
  const [local, setLocal] = useState<string>()

  async function save(e: FormEvent) {
    e.preventDefault()
    if (!/^\d+$/.test(fee)) return setLocal('ফি পূর্ণ টাকায় লিখুন।')
    setLocal(undefined)
    const r = await submit.run(() => api.patch<CourseWithHistory>(`/courses/${course.id}`, { fee: Number(fee) }))
    if (r) {
      setEditing(false)
      setHistory(r.history)
      await qc.invalidateQueries({ queryKey: ['programs'] })
    }
  }

  async function toggleHistory() {
    if (history) return setHistory(null)
    try {
      setHistory(await api.get<FeeChange[]>(`/courses/${course.id}/fee-history`))
    } catch (e) {
      submit.setError(e as never)
    }
  }

  return (
    <>
      <tr>
        <td>{course.name}</td>
        <td className="num">
          {editing ? (
            <form onSubmit={save} className="inline-form">
              <input value={fee} onChange={(e) => setFee(e.target.value.replace(/\D/g, ''))} inputMode="numeric" autoFocus aria-label="New fee" />
              <button className="btn btn-primary btn-small" disabled={submit.pending}>সেভ</button>
              <button type="button" className="btn btn-ghost btn-small" onClick={() => { setEditing(false); setFee(String(course.fee)); submit.reset() }}>বাতিল</button>
            </form>
          ) : (
            <Money value={course.fee} />
          )}
          <FieldError error={submit.error} field="fee" local={local} />
        </td>
        <td className="muted small">{formatDateTime(course.updatedAt)}</td>
        <td className="actions">
          {!editing && <button className="btn btn-small" onClick={() => setEditing(true)}>ফি বদলান</button>}
          <button className="btn btn-ghost btn-small" onClick={toggleHistory}>{history ? 'ইতিহাস লুকান' : 'ইতিহাস'}</button>
        </td>
      </tr>
      {submit.error && submit.error.code !== 'validation_failed' && (
        <tr><td colSpan={4}><ErrorBox error={submit.error} /></td></tr>
      )}
      {history && (
        <tr className="subrow">
          <td colSpan={4}>
            {history.length === 0 ? <span className="muted small">এই কোর্সের ফি এখনো বদলানো হয়নি।</span> : (
              <ul className="history">
                {history.map((h, i) => (
                  <li key={i}>{formatDateTime(h.changedAt)}: <Money value={h.oldFee} /> → <Money value={h.newFee} /></li>
                ))}
              </ul>
            )}
          </td>
        </tr>
      )}
    </>
  )
}
