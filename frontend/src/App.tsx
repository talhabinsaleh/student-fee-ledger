import { useQuery } from '@tanstack/react-query'
import { NavLink, Route, Routes, useLocation } from 'react-router-dom'
import { API_BASE_URL } from './api/client'
import { ErrorBoundary } from './components/ui'
import { useBranch } from './lib/queries'
import { AdmissionPage } from './pages/AdmissionPage'
import { CollectionsPage } from './pages/CollectionsPage'
import { DuesPage } from './pages/DuesPage'
import { SetupPage } from './pages/SetupPage'
import { StudentDetailPage } from './pages/StudentDetailPage'
import { StudentsPage } from './pages/StudentsPage'
import { useDhakaClock } from './lib/useDhakaClock'

const NAV = [
  { to: '/students', label: 'শিক্ষার্থী তালিকা', hint: 'Students' },
  { to: '/admission', label: 'ভর্তি', hint: 'Admission' },
  { to: '/collections', label: 'দৈনিক কালেকশন', hint: 'Daily collection' },
  { to: '/dues', label: 'বকেয়া রিপোর্ট', hint: 'Due report' },
  { to: '/setup', label: 'সেটআপ (অ্যাডমিন)', hint: 'Setup' },
]

export default function App() {
  const location = useLocation()
  return (
    <div className="shell">
      <header className="topbar no-print">
        <div className="brand">
          <span className="brand-mark" aria-hidden>৳</span>
          <div>
            <div className="brand-name">Fee Ledger</div>
            <div className="brand-sub">স্টুডেন্ট ফি ও বকেয়া খাতা</div>
          </div>
        </div>
        <BranchPicker />
        <Clock />
      </header>
      <ServerStatus />
      <div className="body">
        <nav className="sidebar no-print" aria-label="Main">
          {NAV.map((n) => (
            <NavLink key={n.to} to={n.to} className={({ isActive }) => `nav-link ${isActive ? 'active' : ''}`}>
              <span>{n.label}</span>
              <small>{n.hint}</small>
            </NavLink>
          ))}
        </nav>
        <main className="content">
          <ErrorBoundary key={location.pathname}>
            <Routes>
              <Route path="/" element={<StudentsPage />} />
              <Route path="/students" element={<StudentsPage />} />
              <Route path="/students/:id" element={<StudentDetailPage />} />
              <Route path="/admission" element={<AdmissionPage />} />
              <Route path="/collections" element={<CollectionsPage />} />
              <Route path="/dues" element={<DuesPage />} />
              <Route path="/setup" element={<SetupPage />} />
              <Route path="*" element={<div className="card"><h1>পেজটি পাওয়া যায়নি</h1><p>উপরের মেনু থেকে একটি পেজ বেছে নিন।</p></div>} />
            </Routes>
          </ErrorBoundary>
        </main>
      </div>
    </div>
  )
}

function BranchPicker() {
  const { branches, branch, setBranchId, isLoading, error } = useBranch()
  return (
    <label className={`branch-picker ${branch ? '' : 'branch-picker-missing'}`}>
      <span>আমার ব্রাঞ্চ</span>
      <select
        value={branch?.id ?? ''}
        onChange={(e) => setBranchId(Number(e.target.value))}
        disabled={isLoading || branches.length === 0}
        aria-label="Select your branch"
      >
        {!branch && <option value="">{branches.length === 0 ? (isLoading ? 'লোড হচ্ছে…' : error ? 'সার্ভার সংযোগ নেই' : 'আগে সেটআপে ব্রাঞ্চ তৈরি করুন') : '— ব্রাঞ্চ বাছুন —'}</option>}
        {branches.map((b) => (
          <option key={b.id} value={b.id}>
            {b.name} ({b.code})
          </option>
        ))}
      </select>
    </label>
  )
}

function Clock() {
  const now = useDhakaClock()
  return (
    <div className="clock" title="সব সময় বাংলাদেশ সময়ে (Asia/Dhaka) দেখানো হয়">
      <div>{now.time}</div>
      <small>{now.date} · BST</small>
    </div>
  )
}

/** Shows a clear banner when the backend cannot be reached, and hides it again when it is back. */
function ServerStatus() {
  const q = useQuery({
    queryKey: ['health'],
    queryFn: async () => {
      const r = await fetch(`${API_BASE_URL}/health`, { cache: 'no-store' })
      if (!r.ok) throw new Error(`health ${r.status}`)
      return true
    },
    refetchInterval: (query) => (query.state.status === 'error' ? 5_000 : 30_000),
    retry: false,
  })
  if (!q.isError) return null
  return (
    <div className="server-down no-print" role="alert">
      সার্ভারের সাথে সংযোগ নেই ({API_BASE_URL})। নতুন পেমেন্ট এখন নেওয়া যাবে না। সংযোগ ফিরলে এই বার্তা নিজে থেকেই চলে যাবে।
    </div>
  )
}
