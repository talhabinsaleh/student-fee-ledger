import { useMemo, useState, type FormEvent } from 'react'
import { useQueryClient } from '@tanstack/react-query'
import { Link } from 'react-router-dom'
import { api } from '../api/client'
import type { StudentDetail } from '../api/types'
import { Empty, ErrorBox, FieldError, Money, Spinner } from '../components/ui'
import { useBranch, useProgramsQuery } from '../lib/queries'
import { asciiDigits, isValidBdMobile, previewDiscount } from '../lib/format'
import { useSubmitOnce } from '../lib/useSubmitOnce'

export function AdmissionPage() {
  const qc = useQueryClient()
  const { branch } = useBranch()
  const programs = useProgramsQuery()
  const [name, setName] = useState('')
  const [mobile, setMobile] = useState('')
  const [programId, setProgramId] = useState<number | ''>('')
  const [courseIds, setCourseIds] = useState<number[]>([])
  const [discount, setDiscount] = useState('0')
  const [local, setLocal] = useState<Record<string, string>>({})
  const [saved, setSaved] = useState<StudentDetail | null>(null)
  const submit = useSubmitOnce()

  const program = programs.data?.find((p) => p.id === programId)
  const selected = useMemo(() => program?.courses.filter((c) => courseIds.includes(c.id)) ?? [], [program, courseIds])
  const totalFee = selected.reduce((s, c) => s + c.fee, 0)
  const pct = Number(discount)
  const discountOk = discount !== '' && /^\d{1,3}(\.\d{1,2})?$/.test(discount) && pct >= 0 && pct <= 100
  const discountAmount = discountOk ? previewDiscount(totalFee, pct) : 0

  function pickProgram(id: number | '') {
    setProgramId(id)
    // Select every course by default; most students take the whole program.
    setCourseIds(id === '' ? [] : programs.data?.find((p) => p.id === id)?.courses.map((c) => c.id) ?? [])
  }

  async function onSubmit(e: FormEvent) {
    e.preventDefault()
    const errs: Record<string, string> = {}
    if (!branch) errs.branch = 'উপরের ড্রপডাউন থেকে আগে আপনার ব্রাঞ্চ বাছুন।'
    if (!name.trim()) errs.name = 'শিক্ষার্থীর নাম লিখুন।'
    if (!mobile.trim()) errs.mobile = 'মোবাইল নম্বর লিখুন।'
    else if (!isValidBdMobile(mobile)) errs.mobile = 'সঠিক মোবাইল নম্বর দিন, যেমন 01712345678।'
    if (programId === '') errs.programId = 'একটি প্রোগ্রাম বাছুন।'
    if (programId !== '' && courseIds.length === 0) errs.courseIds = 'অন্তত একটি কোর্স বাছুন।'
    if (!discountOk) errs.discountPercent = 'ডিসকাউন্ট ০ থেকে ১০০ এর মধ্যে, দশমিকের পর সর্বোচ্চ ২ ঘর (যেমন 15 বা 12.5)।'
    setLocal(errs)
    if (Object.keys(errs).length) return

    const student = await submit.run((key) =>
      api.post<StudentDetail>('/students', {
        name: name.trim(),
        mobile: asciiDigits(mobile),
        branchId: branch!.id,
        programId,
        courseIds,
        discountPercent: pct,
      }, key),
    )
    if (student) {
      setSaved(student)
      await qc.invalidateQueries({ queryKey: ['students'] })
      await qc.invalidateQueries({ queryKey: ['dues'] })
    }
  }

  function startNew() {
    setSaved(null)
    setName('')
    setMobile('')
    setDiscount('0')
    submit.reset()
  }

  if (saved) return <AdmissionResult student={saved} onNew={startNew} />

  return (
    <div className="page">
      <div className="page-head">
        <h1>ভর্তি</h1>
        <p className="muted">ভর্তি হবে <strong>{branch ? `${branch.name} (${branch.code})` : '—'}</strong> ব্রাঞ্চে। সেভ করার মুহূর্তের কোর্স ফি শিক্ষার্থীর জন্য স্থায়ী হয়ে যায়।</p>
      </div>
      {!branch && <div className="alert alert-warn">ভর্তি নিতে আগে উপরের “আমার ব্রাঞ্চ” ড্রপডাউন থেকে আপনার ব্রাঞ্চ বাছুন।</div>}

      <form className="grid-2" onSubmit={onSubmit} noValidate>
        <section className="card form">
          <h2>শিক্ষার্থীর তথ্য</h2>
          <label>
            নাম
            <input value={name} onChange={(e) => setName(e.target.value)} placeholder="শিক্ষার্থীর পুরো নাম" maxLength={150} autoFocus />
            <FieldError error={submit.error} field="name" local={local.name} />
          </label>
          <label>
            মোবাইল
            <input value={mobile} onChange={(e) => setMobile(e.target.value)} placeholder="01XXXXXXXXX" inputMode="tel" maxLength={20} />
            <FieldError error={submit.error} field="mobile" local={local.mobile} />
          </label>
          <label>
            প্রোগ্রাম
            {programs.isLoading ? <Spinner /> : (
              <select value={programId} onChange={(e) => pickProgram(e.target.value ? Number(e.target.value) : '')}>
                <option value="">— প্রোগ্রাম বাছুন —</option>
                {programs.data?.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
              </select>
            )}
            <FieldError error={submit.error} field="programId" local={local.programId} />
          </label>
          {programs.error && <ErrorBox error={programs.error} onRetry={() => programs.refetch()} />}
          {programs.data?.length === 0 && <Empty>কোনো প্রোগ্রাম নেই। <Link to="/setup">সেটআপ</Link> থেকে আগে প্রোগ্রাম তৈরি করুন।</Empty>}

          {program && (
            <fieldset className="courses">
              <legend>কোর্স (একাধিক বাছাই করা যায়)</legend>
              {program.courses.map((c) => (
                <label key={c.id} className="check">
                  <input
                    type="checkbox"
                    checked={courseIds.includes(c.id)}
                    onChange={(e) => setCourseIds((ids) => (e.target.checked ? [...ids, c.id] : ids.filter((x) => x !== c.id)))}
                  />
                  <span className="grow">{c.name}</span>
                  <Money value={c.fee} />
                </label>
              ))}
              <FieldError error={submit.error} field="courseIds" local={local.courseIds} />
            </fieldset>
          )}

          <label>
            ডিসকাউন্ট (%)
            <input value={discount} onChange={(e) => setDiscount(asciiDigits(e.target.value).replace(/[^\d.]/g, ''))} inputMode="decimal" placeholder="0" style={{ maxWidth: 160 }} />
            <span className="hint">যেমন আগের ব্যাচের শিক্ষার্থী হলে 15। দশমিকের পর সর্বোচ্চ ২ ঘর।</span>
            <FieldError error={submit.error} field="discountPercent" local={local.discountPercent} />
          </label>
        </section>

        <section className="card">
          <h2>হিসাব (প্রিভিউ)</h2>
          {selected.length === 0 ? <Empty>প্রোগ্রাম ও কোর্স বাছাই করলে এখানে হিসাব দেখা যাবে।</Empty> : (
            <table className="table">
              <tbody>
                {selected.map((c) => (
                  <tr key={c.id}><td>{c.name}</td><td className="num"><Money value={c.fee} /></td></tr>
                ))}
                <tr className="total-row"><td>মোট ফি</td><td className="num"><Money value={totalFee} /></td></tr>
                <tr><td>ডিসকাউন্ট {discountOk ? `(${pct}%)` : ''}</td><td className="num">− <Money value={discountAmount} /></td></tr>
                <tr className="grand-row"><td>প্রদেয় (Payable)</td><td className="num"><Money value={totalFee - discountAmount} /></td></tr>
              </tbody>
            </table>
          )}
          <p className="hint">ডিসকাউন্ট = মোট ফি × % ÷ ১০০, পূর্ণ টাকায় রাউন্ড (ঠিক .৫ হলে উপরে)। চূড়ান্ত হিসাব সার্ভার করে।</p>
          <FieldError local={local.branch} />
          <ErrorBox error={submit.error?.code === 'validation_failed' ? null : submit.error} />
          {submit.error?.code === 'duplicate_admission' && typeof submit.error.extra.studentId === 'number' && (
            <p><Link to={`/students/${submit.error.extra.studentId}`}>আগের ভর্তিটি দেখুন →</Link></p>
          )}
          <button className="btn btn-primary btn-block" disabled={submit.pending || !branch}>
            {submit.pending ? 'সেভ হচ্ছে…' : 'ভর্তি সেভ করুন'}
          </button>
        </section>
      </form>
    </div>
  )
}

function AdmissionResult({ student, onNew }: { student: StudentDetail; onNew: () => void }) {
  return (
    <div className="page">
      <div className="alert alert-success">ভর্তি সম্পন্ন হয়েছে — শিক্ষার্থী আইডি #{student.id}</div>
      <section className="card">
        <h2>{student.name} <span className="muted small">· {student.mobile}</span></h2>
        <p className="muted">{student.program.name} · {student.branch.name} ব্রাঞ্চ</p>
        <table className="table">
          <thead><tr><th>কোর্স</th><th className="num">ফি</th></tr></thead>
          <tbody>
            {student.courses.map((c) => <tr key={c.courseId}><td>{c.name}</td><td className="num"><Money value={c.fee} /></td></tr>)}
            <tr className="total-row"><td>মোট ফি</td><td className="num"><Money value={student.totalFee} /></td></tr>
            <tr><td>ডিসকাউন্ট ({student.discountPercent}%)</td><td className="num">− <Money value={student.discountAmount} /></td></tr>
            <tr className="grand-row"><td>প্রদেয় (Payable)</td><td className="num"><Money value={student.totalPayable} /></td></tr>
          </tbody>
        </table>
        <div className="row gap">
          <Link className="btn btn-primary" to={`/students/${student.id}`}>টাকা নিন / বিস্তারিত →</Link>
          <button className="btn" onClick={onNew}>আরেকটি ভর্তি</button>
        </div>
      </section>
    </div>
  )
}
