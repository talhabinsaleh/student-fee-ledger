import { useState, type FormEvent } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { Link, useParams } from 'react-router-dom'
import { api } from '../api/client'
import type { Payment, PaymentReceipt, ReversalResult, StudentDetail } from '../api/types'
import { Empty, ErrorBox, FieldError, Modal, Money, Spinner, Stat } from '../components/ui'
import { useBranch } from '../lib/queries'
import { asciiDigits, dhakaInputToIso, formatDateTime, formatMoney, nowDhakaInput } from '../lib/format'
import { useSubmitOnce } from '../lib/useSubmitOnce'

export function StudentDetailPage() {
  const { id } = useParams()
  const studentId = Number(id)
  const q = useQuery({
    queryKey: ['student', studentId],
    queryFn: ({ signal }) => api.get<StudentDetail>(`/students/${studentId}`, signal),
    enabled: Number.isInteger(studentId) && studentId > 0,
  })
  const [receipt, setReceipt] = useState<{ data: PaymentReceipt; reprint: boolean } | null>(null)
  const [reversing, setReversing] = useState<Payment | null>(null)

  if (!Number.isInteger(studentId) || studentId <= 0) return <div className="card"><ErrorBox error={new Error('Invalid student id')} /></div>
  if (q.isLoading) return <Spinner />
  if (q.error) return <div className="page"><Link to="/students">← তালিকায় ফিরুন</Link><ErrorBox error={q.error} onRetry={() => q.refetch()} /></div>
  const s = q.data!

  return (
    <div className="page">
      <Link to="/students" className="back no-print">← শিক্ষার্থী তালিকা</Link>
      <div className="page-head">
        <h1>{s.name} <span className="muted small">#{s.id}</span></h1>
        <p className="muted">
          📱 <span className="mono">{s.mobile}</span> · {s.program.name} · ভর্তি: {s.branch.name} ব্রাঞ্চ, {formatDateTime(s.admittedAt)}
        </p>
      </div>

      <div className="stats">
        <Stat label="মোট প্রদেয় (Payable)" value={<Money value={s.totalPayable} />} />
        <Stat label="মোট জমা" value={<Money value={s.totalPaid} />} tone="good" />
        <Stat label="বকেয়া (Due)" value={<Money value={s.due} />} tone={s.due > 0 ? 'bad' : 'good'} />
      </div>

      <div className="grid-2">
        <section className="card">
          <h2>কোর্স-ভিত্তিক ফি</h2>
          <table className="table">
            <tbody>
              {s.courses.map((c) => <tr key={c.courseId}><td>{c.name}</td><td className="num"><Money value={c.fee} /></td></tr>)}
              <tr className="total-row"><td>মোট ফি</td><td className="num"><Money value={s.totalFee} /></td></tr>
              <tr><td>ডিসকাউন্ট ({s.discountPercent}%)</td><td className="num">− <Money value={s.discountAmount} /></td></tr>
              <tr className="grand-row"><td>প্রদেয়</td><td className="num"><Money value={s.totalPayable} /></td></tr>
            </tbody>
          </table>
          <p className="hint">ভর্তির সময়ের ফি। পরে কোর্সের ফি বদলালেও এই হিসাব বদলাবে না।</p>
        </section>

        <PaymentForm student={s} onPaid={(r) => setReceipt({ data: r, reprint: false })} />
      </div>

      <section className="card">
        <h2>সব পেমেন্ট ও রিভার্সাল</h2>
        {s.payments.length === 0 ? <Empty>এখনো কোনো পেমেন্ট নেই।</Empty> : (
          <div className="table-wrap">
            <table className="table">
              <thead>
                <tr><th>রসিদ নং</th><th>টাকা নেওয়ার সময়</th><th>ব্রাঞ্চ</th><th className="num">টাকা</th><th>অবস্থা</th><th /></tr>
              </thead>
              <tbody>
                {s.payments.map((p) => (
                  <tr key={p.id} className={p.isReversed ? 'reversed' : ''}>
                    <td className="mono">{p.receiptNo}</td>
                    <td>
                      {formatDateTime(p.receivedAt)}
                      {p.createdAt.slice(0, 16) !== p.receivedAt.slice(0, 16) && Math.abs(Date.parse(p.createdAt) - Date.parse(p.receivedAt)) > 60_000 && (
                        <div className="muted small">এন্ট্রি: {formatDateTime(p.createdAt)}</div>
                      )}
                    </td>
                    <td>{p.branch.name}</td>
                    <td className="num"><Money value={p.amount} /></td>
                    <td>
                      {p.reversal ? (
                        <div>
                          <span className="badge badge-bad">রিভার্স হয়েছে</span>
                          <div className="small">{formatDateTime(p.reversal.reversedAt)} · {p.reversal.reversedAtBranch.name}</div>
                          <div className="small muted">কারণ: {p.reversal.reason}</div>
                        </div>
                      ) : <span className="badge badge-good">বৈধ</span>}
                    </td>
                    <td className="actions no-print">
                      <button className="btn btn-small" onClick={() => setReceipt({ reprint: true, data: { payment: p, studentName: s.name, studentMobile: s.mobile, programName: s.program.name, totalPayable: s.totalPayable, totalPaid: s.totalPaid, due: s.due } })}>রসিদ</button>
                      {!p.isReversed && <button className="btn btn-small btn-danger" onClick={() => setReversing(p)}>Reverse</button>}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>

      {receipt && <ReceiptModal receipt={receipt.data} reprint={receipt.reprint} onClose={() => setReceipt(null)} />}
      {reversing && <ReverseModal payment={reversing} onClose={() => setReversing(null)} />}
    </div>
  )
}

function PaymentForm({ student, onPaid }: { student: StudentDetail; onPaid: (r: PaymentReceipt) => void }) {
  const qc = useQueryClient()
  const { branch } = useBranch()
  const [amount, setAmount] = useState('')
  const [useCustomTime, setUseCustomTime] = useState(false)
  const [receivedAt, setReceivedAt] = useState('')
  const [local, setLocal] = useState<Record<string, string>>({})
  const submit = useSubmitOnce()

  async function onSubmit(e: FormEvent) {
    e.preventDefault()
    const errs: Record<string, string> = {}
    const n = Number(amount)
    if (!branch) errs.branch = 'উপরের ড্রপডাউন থেকে আগে আপনার ব্রাঞ্চ বাছুন।'
    if (!amount) errs.amount = 'টাকার পরিমাণ লিখুন।'
    else if (!/^\d+$/.test(amount) || n <= 0) errs.amount = 'টাকা পূর্ণ সংখ্যায় এবং ০-এর বেশি হতে হবে।'
    else if (n > student.due) errs.amount = `বকেয়ার (${formatMoney(student.due)}) চেয়ে বেশি টাকা নেওয়া যাবে না।`
    if (useCustomTime) {
      if (!receivedAt) errs.receivedAt = 'টাকা নেওয়ার সময় দিন, অথবা “এখনই” বেছে নিন।'
      else if (receivedAt > nowDhakaInput()) errs.receivedAt = 'টাকা নেওয়ার সময় ভবিষ্যতের হতে পারবে না।'
    }
    setLocal(errs)
    if (Object.keys(errs).length) return

    const r = await submit.run((key) =>
      api.post<PaymentReceipt>(`/students/${student.id}/payments`, {
        branchId: branch!.id,
        amount: n,
        receivedAt: useCustomTime ? dhakaInputToIso(receivedAt) : null,
      }, key),
    )
    if (r) {
      setAmount('')
      setUseCustomTime(false)
      setReceivedAt('')
      onPaid(r)
    }
    // Refresh either way: after a 422 the due may have changed because another cashier just took money.
    await Promise.all([
      qc.invalidateQueries({ queryKey: ['student', student.id] }),
      qc.invalidateQueries({ queryKey: ['students'] }),
      qc.invalidateQueries({ queryKey: ['collections'] }),
      qc.invalidateQueries({ queryKey: ['dues'] }),
    ])
  }

  const fullyPaid = student.due <= 0
  return (
    <section className="card">
      <h2>টাকা নাও</h2>
      {fullyPaid ? (
        <div className="alert alert-success">এই শিক্ষার্থীর সব টাকা পরিশোধ হয়েছে। কোনো বকেয়া নেই।</div>
      ) : (
        <form className="form" onSubmit={onSubmit} noValidate>
          <p className="muted small">
            ব্রাঞ্চ: <strong>{branch ? `${branch.name} (${branch.code})` : '— বাছাই করা হয়নি —'}</strong> · বর্তমান বকেয়া <strong>{formatMoney(student.due)}</strong>
          </p>
          <label>
            টাকার পরিমাণ (৳)
            <div className="row gap">
              <input
                value={amount}
                onChange={(e) => setAmount(asciiDigits(e.target.value).replace(/[^\d]/g, ''))}
                inputMode="numeric"
                placeholder="যেমন 5000"
                className="amount-input"
                aria-label="Amount"
              />
              <button type="button" className="btn btn-ghost btn-small" onClick={() => setAmount(String(student.due))}>পুরো বকেয়া</button>
            </div>
            <FieldError error={submit.error} field="amount" local={local.amount} />
          </label>

          <div className="radio-row">
            <label className="check"><input type="radio" checked={!useCustomTime} onChange={() => setUseCustomTime(false)} /> এখনই নেওয়া হলো</label>
            <label className="check"><input type="radio" checked={useCustomTime} onChange={() => { setUseCustomTime(true); setReceivedAt(receivedAt || nowDhakaInput()) }} /> অন্য সময়ে নেওয়া হয়েছিল</label>
          </div>
          {useCustomTime && (
            <label>
              টাকা নেওয়ার সময় (বাংলাদেশ সময়)
              <input type="datetime-local" value={receivedAt} max={nowDhakaInput()} onChange={(e) => setReceivedAt(e.target.value)} />
              <FieldError error={submit.error} field="receivedAt" local={local.receivedAt} />
            </label>
          )}

          <FieldError local={local.branch} />
          <ErrorBox error={submit.error?.code === 'validation_failed' ? null : submit.error} />
          <button className="btn btn-primary btn-block" disabled={submit.pending || !branch}>
            {submit.pending ? 'প্রক্রিয়া চলছে…' : `টাকা নাও${amount ? ` — ${formatMoney(Number(amount))}` : ''}`}
          </button>
        </form>
      )}
    </section>
  )
}

function ReverseModal({ payment, onClose }: { payment: Payment; onClose: () => void }) {
  const qc = useQueryClient()
  const { branch } = useBranch()
  const [reason, setReason] = useState('')
  const [local, setLocal] = useState<string>()
  const submit = useSubmitOnce()

  async function onSubmit(e: FormEvent) {
    e.preventDefault()
    if (!reason.trim()) return setLocal('রিভার্স করার কারণ লিখতে হবে।')
    setLocal(undefined)
    const r = await submit.run((key) =>
      api.post<ReversalResult>(`/payments/${payment.id}/reversal`, { reason: reason.trim(), branchId: branch?.id ?? null }, key),
    )
    await Promise.all([
      qc.invalidateQueries({ queryKey: ['student', payment.studentId] }),
      qc.invalidateQueries({ queryKey: ['students'] }),
      qc.invalidateQueries({ queryKey: ['collections'] }),
      qc.invalidateQueries({ queryKey: ['dues'] }),
    ])
    if (r) onClose()
  }

  return (
    <Modal title="পেমেন্ট রিভার্স করুন" onClose={onClose}>
      <form className="form" onSubmit={onSubmit} noValidate>
        <div className="alert alert-warn">
          রসিদ <strong className="mono">{payment.receiptNo}</strong> — <strong>{formatMoney(payment.amount)}</strong>, {formatDateTime(payment.receivedAt)}।
          পেমেন্ট মুছে ফেলা হবে না; একটি রিভার্সাল রেকর্ড যোগ হবে এবং বকেয়া {formatMoney(payment.amount)} বাড়বে। এটি আর ফেরানো যাবে না।
        </div>
        <label>
          কারণ (আবশ্যক)
          <textarea value={reason} onChange={(e) => setReason(e.target.value)} rows={3} maxLength={500} placeholder="যেমন: ভুল শিক্ষার্থীর নামে নেওয়া হয়েছিল / ভুল অঙ্ক লেখা হয়েছিল" />
          <FieldError error={submit.error} field="reason" local={local} />
        </label>
        <ErrorBox error={submit.error?.code === 'validation_failed' ? null : submit.error} />
        <div className="row gap end">
          <button type="button" className="btn" onClick={onClose}>বাতিল</button>
          <button className="btn btn-danger" disabled={submit.pending}>{submit.pending ? 'রিভার্স হচ্ছে…' : 'নিশ্চিত — Reverse'}</button>
        </div>
      </form>
    </Modal>
  )
}

function ReceiptModal({ receipt, reprint, onClose }: { receipt: PaymentReceipt; reprint: boolean; onClose: () => void }) {
  const p = receipt.payment
  const [printedAt] = useState(() => new Date().toISOString())
  return (
    <Modal title={reprint ? 'মানি রসিদ (কপি)' : 'মানি রসিদ'} onClose={onClose}>
      <div className="receipt print-area">
        <div className="receipt-head">
          <div className="receipt-brand">Fee Ledger · {p.branch.name} ব্রাঞ্চ</div>
          <div className="receipt-no">রসিদ নং <span className="mono">{p.receiptNo}</span></div>
        </div>
        {p.isReversed && <div className="stamp">REVERSED</div>}
        <dl>
          <dt>শিক্ষার্থী</dt><dd>{receipt.studentName} (#{p.studentId}) · {receipt.studentMobile}</dd>
          <dt>প্রোগ্রাম</dt><dd>{receipt.programName}</dd>
          <dt>টাকা নেওয়ার সময়</dt><dd>{formatDateTime(p.receivedAt)} (BST)</dd>
          <dt>পরিমাণ</dt><dd className="receipt-amount">{formatMoney(p.amount)}</dd>
          <dt>মোট প্রদেয়</dt><dd>{formatMoney(receipt.totalPayable)}</dd>
          <dt>{reprint ? 'আজ পর্যন্ত মোট জমা' : 'এই পেমেন্টসহ মোট জমা'}</dt><dd>{formatMoney(receipt.totalPaid)}</dd>
          <dt>{reprint ? 'আজকের বকেয়া' : 'বাকি বকেয়া'}</dt><dd>{formatMoney(receipt.due)}</dd>
        </dl>
        <div className="receipt-foot muted small">
          এন্ট্রি: {formatDateTime(p.createdAt)}{reprint && ` · কপি প্রিন্ট: ${formatDateTime(printedAt)}`} · ক্যাশিয়ারের স্বাক্ষর ____________
        </div>
      </div>
      <div className="row gap end no-print">
        <button className="btn" onClick={onClose}>বন্ধ</button>
        <button className="btn btn-primary" onClick={() => window.print()}>প্রিন্ট</button>
      </div>
    </Modal>
  )
}
