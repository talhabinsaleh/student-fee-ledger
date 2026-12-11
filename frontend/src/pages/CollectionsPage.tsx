import { useQuery } from '@tanstack/react-query'
import { Link, useSearchParams } from 'react-router-dom'
import { api } from '../api/client'
import type { CollectionReport } from '../api/types'
import { Empty, ErrorBox, Money, Spinner, Stat } from '../components/ui'
import { useBranch } from '../lib/queries'
import { addDays, formatDateTime, formatDay, formatTime, todayInDhaka } from '../lib/format'

export function CollectionsPage() {
  const { branches, branch: myBranch } = useBranch()
  const [params, setParams] = useSearchParams()
  const today = todayInDhaka()
  const date = params.get('date') || today
  const branchId = Number(params.get('branch') || myBranch?.id || 0)
  const branch = branches.find((b) => b.id === branchId)

  const set = (k: string, v: string) => {
    const next = new URLSearchParams(params)
    next.set(k, v)
    setParams(next, { replace: true })
  }

  const q = useQuery({
    queryKey: ['collections', branchId, date],
    queryFn: ({ signal }) => api.get<CollectionReport>(`/branches/${branchId}/collections?date=${date}`, signal),
    enabled: branchId > 0,
    refetchInterval: date === today ? 30_000 : false,
  })
  const r = q.data

  return (
    <div className="page">
      <div className="page-head row between">
        <div>
          <h1>দৈনিক কালেকশন</h1>
          <p className="muted">দিন মানে বাংলাদেশ সময়ের দিন (রাত ১২টা থেকে রাত ১২টা)। পেমেন্ট গোনা হয় টাকা নেওয়ার দিনে; রিভার্সাল গোনা হয় যেদিন রিভার্স হয়েছে সেদিন, মূল পেমেন্টের ব্রাঞ্চে।</p>
        </div>
        <button className="btn no-print" onClick={() => window.print()} disabled={!r}>প্রিন্ট</button>
      </div>

      <div className="card filters no-print">
        <select value={branchId || ''} onChange={(e) => set('branch', e.target.value)} aria-label="Branch">
          {!branchId && <option value="">— ব্রাঞ্চ বাছুন —</option>}
          {branches.map((b) => <option key={b.id} value={b.id}>{b.name} ({b.code})</option>)}
        </select>
        <button className="btn btn-small" onClick={() => set('date', addDays(date, -1))} aria-label="Previous day">←</button>
        <input type="date" value={date} max={today} onChange={(e) => e.target.value && set('date', e.target.value)} aria-label="Date" />
        <button className="btn btn-small" onClick={() => set('date', addDays(date, 1))} disabled={date >= today} aria-label="Next day">→</button>
        {date !== today && <button className="btn btn-ghost btn-small" onClick={() => set('date', today)}>আজ</button>}
      </div>

      <div className="print-area">
        <h2 className="print-only">দৈনিক কালেকশন — {branch?.name} — {formatDay(date)}</h2>
        {!branchId ? <Empty>রিপোর্ট দেখতে একটি ব্রাঞ্চ বাছুন।</Empty> : q.isLoading ? <Spinner /> : q.error ? <ErrorBox error={q.error} onRetry={() => q.refetch()} /> : r && (
          <>
            <p className="muted small">{r.branch.name} ({r.branch.code}) · {formatDay(r.date)} · {r.timeZone} · রিপোর্ট তৈরি {formatDateTime(r.generatedAt)}</p>
            <div className="stats">
              <Stat label={`পেমেন্ট (${r.totals.paymentCount}টি)`} value={<Money value={r.totals.paymentTotal} />} tone="good" />
              <Stat label={`রিভার্সাল (${r.totals.reversalCount}টি)`} value={<>− <Money value={r.totals.reversalTotal} /></>} tone="bad" />
              <Stat label="নিট কালেকশন (ক্যাশে থাকার কথা)" value={<Money value={r.totals.netCollection} />} />
            </div>

            <section className="card">
              <h2>পেমেন্ট</h2>
              {r.payments.length === 0 ? <Empty>এই দিনে কোনো পেমেন্ট নেই।</Empty> : (
                <div className="table-wrap">
                  <table className="table compact">
                    <thead><tr><th>সময়</th><th>রসিদ নং</th><th>শিক্ষার্থী</th><th className="num">টাকা</th></tr></thead>
                    <tbody>
                      {r.payments.map((p) => (
                        <tr key={p.paymentId}>
                          <td>{formatTime(p.receivedAt)}{p.enteredLater && <div className="badge badge-warn" title={`এন্ট্রি: ${formatDateTime(p.createdAt)}`}>পরে এন্ট্রি</div>}</td>
                          <td className="mono">{p.receiptNo}</td>
                          <td><Link to={`/students/${p.studentId}`}>{p.studentName}</Link></td>
                          <td className="num"><Money value={p.amount} /></td>
                        </tr>
                      ))}
                      <tr className="total-row"><td colSpan={3}>মোট</td><td className="num"><Money value={r.totals.paymentTotal} /></td></tr>
                    </tbody>
                  </table>
                </div>
              )}
            </section>

            <section className="card">
              <h2>রিভার্সাল</h2>
              {r.reversals.length === 0 ? <Empty>এই দিনে কোনো রিভার্সাল নেই।</Empty> : (
                <div className="table-wrap">
                  <table className="table compact">
                    <thead><tr><th>রিভার্সের সময়</th><th>রসিদ নং</th><th>শিক্ষার্থী</th><th>মূল পেমেন্ট</th><th>কারণ</th><th className="num">টাকা</th></tr></thead>
                    <tbody>
                      {r.reversals.map((x) => (
                        <tr key={x.reversalId}>
                          <td>{formatTime(x.reversedAt)}<div className="muted small">{x.reversedAtBranch.name}</div></td>
                          <td className="mono">{x.receiptNo}</td>
                          <td><Link to={`/students/${x.studentId}`}>{x.studentName}</Link></td>
                          <td className="small">{formatDateTime(x.paymentReceivedAt)}</td>
                          <td className="small">{x.reason}</td>
                          <td className="num">− <Money value={x.amount} /></td>
                        </tr>
                      ))}
                      <tr className="total-row"><td colSpan={5}>মোট</td><td className="num">− <Money value={r.totals.reversalTotal} /></td></tr>
                    </tbody>
                  </table>
                </div>
              )}
            </section>
          </>
        )}
      </div>
    </div>
  )
}
