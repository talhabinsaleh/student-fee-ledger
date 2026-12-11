import { useState } from 'react'
import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { Link, useNavigate, useSearchParams } from 'react-router-dom'
import { api } from '../api/client'
import type { Paged, StudentSummary } from '../api/types'
import { Empty, ErrorBox, Money, Spinner } from '../components/ui'
import { useBranch, useProgramsQuery } from '../lib/queries'
import { formatDate } from '../lib/format'
import { useDebounced } from '../lib/useSubmitOnce'

const PAGE_SIZE = 25

export function StudentsPage() {
  const navigate = useNavigate()
  const [params, setParams] = useSearchParams()
  const { branches } = useBranch()
  const programs = useProgramsQuery()
  const [search, setSearch] = useState(params.get('q') ?? '')
  const debounced = useDebounced(search.trim(), 300)
  const branchId = params.get('branch') ?? ''
  const programId = params.get('program') ?? ''
  const dueOnly = params.get('due') === '1'
  const sort = params.get('sort') ?? ''
  const page = Math.max(1, Number(params.get('page') ?? 1))

  const set = (k: string, v: string) => {
    const next = new URLSearchParams(params)
    if (v) next.set(k, v); else next.delete(k)
    if (k !== 'page') next.delete('page')
    setParams(next, { replace: true })
  }

  const qs = new URLSearchParams({ page: String(page), pageSize: String(PAGE_SIZE) })
  if (debounced) qs.set('search', debounced)
  if (branchId) qs.set('branchId', branchId)
  if (programId) qs.set('programId', programId)
  if (dueOnly) qs.set('hasDue', 'true')
  if (sort) qs.set('sort', sort)

  const q = useQuery({
    queryKey: ['students', qs.toString()],
    queryFn: ({ signal }) => api.get<Paged<StudentSummary>>(`/students?${qs}`, signal),
    placeholderData: keepPreviousData,
  })

  const pages = q.data ? Math.max(1, Math.ceil(q.data.totalCount / PAGE_SIZE)) : 1

  return (
    <div className="page">
      <div className="page-head row between">
        <div>
          <h1>শিক্ষার্থী তালিকা</h1>
          <p className="muted">নাম বা মোবাইল নম্বর দিয়ে খুঁজুন। সারিতে ক্লিক করলে বিস্তারিত ও টাকা নেওয়ার পেজ খুলবে।</p>
        </div>
        <Link to="/admission" className="btn btn-primary">+ নতুন ভর্তি</Link>
      </div>

      <div className="card filters">
        <input
          className="search"
          value={search}
          onChange={(e) => { setSearch(e.target.value); set('q', e.target.value) }}
          placeholder="🔍 নাম বা মোবাইল (যেমন Rahim বা 01712…)"
          aria-label="Search by name or mobile"
          autoFocus
        />
        <select value={branchId} onChange={(e) => set('branch', e.target.value)} aria-label="Branch filter">
          <option value="">সব ব্রাঞ্চ</option>
          {branches.map((b) => <option key={b.id} value={b.id}>{b.name}</option>)}
        </select>
        <select value={programId} onChange={(e) => set('program', e.target.value)} aria-label="Program filter">
          <option value="">সব প্রোগ্রাম</option>
          {programs.data?.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
        </select>
        <select value={sort} onChange={(e) => set('sort', e.target.value)} aria-label="Sort">
          <option value="">নতুন ভর্তি আগে</option>
          <option value="due">বেশি বকেয়া আগে</option>
          <option value="name">নাম (A–Z)</option>
        </select>
        <label className="check">
          <input type="checkbox" checked={dueOnly} onChange={(e) => set('due', e.target.checked ? '1' : '')} /> শুধু বকেয়া আছে
        </label>
      </div>

      <section className="card">
        {q.isLoading ? <Spinner /> : q.error ? <ErrorBox error={q.error} onRetry={() => q.refetch()} /> : q.data!.items.length === 0 ? (
          <Empty>{debounced || branchId || programId || dueOnly ? 'এই খোঁজে কোনো শিক্ষার্থী পাওয়া যায়নি।' : 'এখনো কোনো শিক্ষার্থী ভর্তি হয়নি।'}</Empty>
        ) : (
          <>
            <div className="table-wrap">
              <table className="table hover cards-on-phone">
                <thead>
                  <tr>
                    <th>#</th><th>নাম</th><th>মোবাইল</th><th>প্রোগ্রাম</th><th>ব্রাঞ্চ</th>
                    <th className="num">মোট প্রদেয়</th><th className="num">মোট জমা</th><th className="num">বকেয়া</th>
                  </tr>
                </thead>
                <tbody>
                  {q.data!.items.map((s) => (
                    <tr key={s.id} onClick={() => navigate(`/students/${s.id}`)} tabIndex={0} onKeyDown={(e) => e.key === 'Enter' && navigate(`/students/${s.id}`)}>
                      <td className="muted col-id">{s.id}</td>
                      <td className="col-name"><Link to={`/students/${s.id}`} onClick={(e) => e.stopPropagation()}>{s.name}</Link><div className="muted small">ভর্তি {formatDate(s.admittedAt)}</div></td>
                      <td className="mono" data-label="মোবাইল">{s.mobile}</td>
                      <td data-label="প্রোগ্রাম">{s.program.name}</td>
                      <td data-label="ব্রাঞ্চ">{s.branch.name}</td>
                      <td className="num" data-label="মোট প্রদেয়"><Money value={s.totalPayable} /></td>
                      <td className="num" data-label="মোট জমা"><Money value={s.totalPaid} /></td>
                      <td className="num" data-label="বকেয়া">{s.due > 0 ? <Money value={s.due} className="due" /> : <span className="badge badge-good">পরিশোধিত</span>}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <div className="pager">
              <span className="muted small">মোট {q.data!.totalCount} জন {q.isFetching && '· আপডেট হচ্ছে…'}</span>
              <div className="row gap">
                <button className="btn btn-small" disabled={page <= 1} onClick={() => set('page', String(page - 1))}>← আগের</button>
                <span className="small">পৃষ্ঠা {page} / {pages}</span>
                <button className="btn btn-small" disabled={page >= pages} onClick={() => set('page', String(page + 1))}>পরের →</button>
              </div>
            </div>
          </>
        )}
      </section>
    </div>
  )
}
