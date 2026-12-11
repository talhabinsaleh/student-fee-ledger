import { Component, useEffect, useRef, type ErrorInfo, type ReactNode } from 'react'
import { createPortal } from 'react-dom'
import { ApiError, toApiError } from '../api/client'
import { formatMoney } from '../lib/format'

/** A request error, shown as a sentence a cashier understands, with an optional retry button. */
export function ErrorBox({ error, onRetry, title }: { error: unknown; onRetry?: () => void; title?: string }) {
  if (!error) return null
  const e = toApiError(error)
  return (
    <div className="alert alert-error" role="alert">
      <div>
        {title && <strong>{title} </strong>}
        {e.friendly}
        {e.code === 'validation_failed' && Object.keys(e.fieldErrors).length > 0 && (
          <ul className="field-list">
            {Object.entries(e.fieldErrors).map(([k, v]) => (
              <li key={k}>{v.join(' ')}</li>
            ))}
          </ul>
        )}
      </div>
      {onRetry && (e.status === 0 || e.status >= 500 || e.code === 'student_busy') && (
        <button type="button" className="btn btn-small" onClick={onRetry}>
          আবার চেষ্টা করুন
        </button>
      )}
    </div>
  )
}

export function FieldError({ error, field, local }: { error?: ApiError | null; field?: string; local?: string }) {
  const msg = local ?? (field ? error?.field(field) : undefined)
  return msg ? <div className="field-error">{msg}</div> : null
}

export function Money({ value, className }: { value: number; className?: string }) {
  return <span className={`money ${className ?? ''}`}>{formatMoney(value)}</span>
}

export function Spinner({ label = 'লোড হচ্ছে…' }: { label?: string }) {
  return (
    <div className="spinner-row" role="status">
      <span className="spinner" aria-hidden /> {label}
    </div>
  )
}

export function Empty({ children }: { children: ReactNode }) {
  return <div className="empty">{children}</div>
}

export function Stat({ label, value, tone }: { label: string; value: ReactNode; tone?: 'good' | 'bad' | 'muted' }) {
  return (
    <div className={`stat ${tone ? `stat-${tone}` : ''}`}>
      <div className="stat-label">{label}</div>
      <div className="stat-value">{value}</div>
    </div>
  )
}

export function Modal({ title, onClose, children, wide }: { title: string; onClose: () => void; children: ReactNode; wide?: boolean }) {
  const ref = useRef<HTMLDivElement>(null)
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === 'Escape' && onClose()
    document.addEventListener('keydown', onKey)
    ref.current?.querySelector<HTMLElement>('textarea, input, button')?.focus()
    return () => document.removeEventListener('keydown', onKey)
  }, [onClose])
  // Portal to <body> so printing can show only the modal (the receipt) and hide the app behind it.
  return createPortal(
    <div className="modal-backdrop" onMouseDown={(e) => e.target === e.currentTarget && onClose()}>
      <div className={`modal ${wide ? 'modal-wide' : ''}`} role="dialog" aria-modal="true" aria-label={title} ref={ref}>
        <div className="modal-head">
          <h2>{title}</h2>
          <button type="button" className="icon-btn" onClick={onClose} aria-label="বন্ধ করুন">
            ×
          </button>
        </div>
        {children}
      </div>
    </div>,
    document.body,
  )
}

/** Catches render errors so the cashier never sees a blank white page. */
export class ErrorBoundary extends Component<{ children: ReactNode }, { error: Error | null }> {
  state = { error: null as Error | null }

  static getDerivedStateFromError(error: Error) {
    return { error }
  }

  componentDidCatch(error: Error, info: ErrorInfo) {
    console.error('UI crashed', error, info.componentStack)
  }

  render() {
    if (!this.state.error) return this.props.children
    return (
      <div className="crash">
        <h1>দুঃখিত, এই পেজে একটি সমস্যা হয়েছে</h1>
        <p>আপনার কোনো তথ্য হারায়নি — সেভ করা সব পেমেন্ট সার্ভারে নিরাপদে আছে। পেজটি আবার লোড করুন।</p>
        <p className="muted small">{this.state.error.message}</p>
        <button className="btn btn-primary" onClick={() => window.location.reload()}>
          পেজ আবার লোড করুন
        </button>
      </div>
    )
  }
}

export interface CourseLine { key: number; name: string; fee: number; discount: number; payable: number }

/** Course-wise fee → discount → payable, with totals. Used by the admission preview, admission result and student page. */
export function CourseBreakdown({ lines, percent, totalFee, discount, payable }: {
  lines: CourseLine[]; percent: number | null; totalFee: number; discount: number; payable: number
}) {
  return (
    <div className="table-wrap">
      <table className="table breakdown">
        <thead>
          <tr><th>কোর্স</th><th className="num">ফি</th><th className="num">ডিসকাউন্ট{percent !== null && ` (${percent}%)`}</th><th className="num">প্রদেয়</th></tr>
        </thead>
        <tbody>
          {lines.map((c) => (
            <tr key={c.key}>
              <td>{c.name}</td>
              <td className="num"><Money value={c.fee} /></td>
              <td className="num muted">{c.discount > 0 ? <>− <Money value={c.discount} /></> : '—'}</td>
              <td className="num"><Money value={c.payable} /></td>
            </tr>
          ))}
        </tbody>
        <tfoot>
          <tr className="grand-row">
            <td>মোট</td>
            <td className="num"><Money value={totalFee} /></td>
            <td className="num">{discount > 0 ? <>− <Money value={discount} /></> : '—'}</td>
            <td className="num"><Money value={payable} /></td>
          </tr>
        </tfoot>
      </table>
    </div>
  )
}
