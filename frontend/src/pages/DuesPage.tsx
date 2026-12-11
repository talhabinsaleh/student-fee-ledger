import { useQuery } from '@tanstack/react-query'
import { Link, useSearchParams } from 'react-router-dom'
import { api } from '../api/client'
import type { DueReport } from '../api/types'
import { Empty, ErrorBox, Money, Spinner, Stat } from '../components/ui'
import { useBranch } from '../lib/queries'
import { formatDateTime } from '../lib/format'

/** Bonus: total due of everyone admitted at a branch, split by program. */
export function DuesPage() {
  const { branches, branch: myBranch } = useBranch()
  const [params, setParams] = useSearchParams()
  const branchId = Number(params.get('branch') || myBranch?.id || 0)

  const q = useQuery({
    queryKey: ['dues', branchId],
    queryFn: ({ signal }) => api.get<DueReport>(`/branches/${branchId}/dues`, signal),
    enabled: branchId > 0,
  })
  const r = q.data

  return (
    <div className="page">
      <div className="page-head row between">
        <div>
          <h1>ব্রাঞ্চের বকেয়া রিপোর্ট</h1>
          <p className="muted">এই ব্রাঞ্চে ভর্তি হওয়া সব শিক্ষার্থীর মোট বকেয়া, প্রোগ্রাম অনুযায়ী। (যে ব্রাঞ্চেই টাকা দিক, শিক্ষার্থী তার ভর্তির ব্রাঞ্চে গোনা হয়।)</p>
        </div>
        <button className="btn no-print" onClick={() => window.print()} disabled={!r}>প্রিন্ট</button>
      </div>

      <div className="card filters no-print">
        <select value={branchId || ''} onChange={(e) => setParams({ branch: e.target.value }, { replace: true })} aria-label="Branch">
          {!branchId && <option value="">— ব্রাঞ্চ বাছুন —</option>}
          {branches.map((b) => <option key={b.id} value={b.id}>{b.name} ({b.code})</option>)}
        </select>
      </div>

      <div className="print-area">
        {!branchId ? <Empty>রিপোর্ট দেখতে একটি ব্রাঞ্চ বাছুন।</Empty> : q.isLoading ? <Spinner /> : q.error ? <ErrorBox error={q.error} onRetry={() => q.refetch()} /> : r && (
          <>
            <p className="muted small">{r.branch.name} ({r.branch.code}) · রিপোর্ট তৈরি {formatDateTime(r.generatedAt)}</p>
            <div className="stats">
              <Stat label="মোট প্রদেয়" value={<Money value={r.totalPayable} />} />
              <Stat label="মোট জমা" value={<Money value={r.totalPaid} />} tone="good" />
              <Stat label={`মোট বকেয়া (${r.studentsWithDue}/${r.studentCount} জন)`} value={<Money value={r.totalDue} />} tone="bad" />
            </div>
            <section className="card">
              {r.programs.length === 0 ? <Empty>এই ব্রাঞ্চে এখনো কেউ ভর্তি হয়নি।</Empty> : (
                <table className="table">
                  <thead>
                    <tr><th>প্রোগ্রাম</th><th className="num">শিক্ষার্থী</th><th className="num">বকেয়া আছে</th><th className="num">প্রদেয়</th><th className="num">জমা</th><th className="num">বকেয়া</th></tr>
                  </thead>
                  <tbody>
                    {r.programs.map((p) => (
                      <tr key={p.programId}>
                        <td><Link to={`/students?branch=${r.branch.id}&program=${p.programId}&due=1`}>{p.programName}</Link></td>
                        <td className="num">{p.studentCount}</td>
                        <td className="num">{p.studentsWithDue}</td>
                        <td className="num"><Money value={p.totalPayable} /></td>
                        <td className="num"><Money value={p.totalPaid} /></td>
                        <td className="num"><Money value={p.totalDue} className={p.totalDue > 0 ? 'due' : ''} /></td>
                      </tr>
                    ))}
                    <tr className="grand-row">
                      <td>মোট</td><td className="num">{r.studentCount}</td><td className="num">{r.studentsWithDue}</td>
                      <td className="num"><Money value={r.totalPayable} /></td><td className="num"><Money value={r.totalPaid} /></td><td className="num"><Money value={r.totalDue} /></td>
                    </tr>
                  </tbody>
                </table>
              )}
            </section>
          </>
        )}
      </div>
    </div>
  )
}
