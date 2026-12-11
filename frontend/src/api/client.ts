import { formatMoney } from '../lib/format'

/** Backend base URL. Change it with VITE_API_BASE_URL (see frontend/.env.example). */
export const API_BASE_URL = (import.meta.env.VITE_API_BASE_URL as string | undefined)?.replace(/\/+$/, '') || 'http://localhost:8080'

const TIMEOUT_MS = 15_000

/** Everything that can go wrong with a request, already turned into something a cashier can read. */
export class ApiError extends Error {
  readonly status: number // 0 = no response (server down / network / timeout)
  readonly code: string
  readonly detail: string
  readonly fieldErrors: Record<string, string[]>
  readonly extra: Record<string, unknown>

  constructor(status: number, code: string, detail: string, fieldErrors: Record<string, string[]> = {}, extra: Record<string, unknown> = {}) {
    super(detail)
    this.status = status
    this.code = code
    this.detail = detail
    this.fieldErrors = fieldErrors
    this.extra = extra
  }

  /** The friendly (Bangla) sentence to show on screen. */
  get friendly(): string {
    return friendlyMessage(this)
  }

  field(name: string): string | undefined {
    const key = Object.keys(this.fieldErrors).find((k) => k.toLowerCase() === name.toLowerCase())
    return key ? this.fieldErrors[key]?.join(' ') : undefined
  }
}

export function friendlyMessage(e: ApiError): string {
  switch (e.code) {
    case 'network':
      return 'সার্ভারের সাথে যোগাযোগ করা যাচ্ছে না। সার্ভার চালু আছে কি না এবং নেটওয়ার্ক সংযোগ ঠিক আছে কি না দেখে আবার চেষ্টা করুন।'
    case 'timeout':
      return 'সার্ভার সময়মতো সাড়া দেয়নি। কাজটি হয়েছে কি না নিশ্চিত হতে পেজটি রিফ্রেশ করে দেখুন, তারপর প্রয়োজনে আবার চেষ্টা করুন।'
    case 'amount_exceeds_due': {
      const due = typeof e.extra.due === 'number' ? e.extra.due : undefined
      return due !== undefined
        ? `টাকার পরিমাণ বকেয়ার চেয়ে বেশি। এই শিক্ষার্থীর বর্তমান বকেয়া ${formatMoney(due)}।`
        : 'টাকার পরিমাণ বকেয়ার চেয়ে বেশি।'
    }
    case 'already_fully_paid':
      return 'এই শিক্ষার্থীর কোনো বকেয়া নেই, তাই আর টাকা নেওয়া যাবে না।'
    case 'already_reversed':
      return 'এই পেমেন্টটি আগেই রিভার্স করা হয়েছে। একটি পেমেন্ট একবারই রিভার্স করা যায়।'
    case 'student_busy':
      return 'এই শিক্ষার্থীর আরেকটি লেনদেন এই মুহূর্তে চলছে। কয়েক সেকেন্ড পরে আবার চেষ্টা করুন।'
    case 'duplicate_admission':
      return 'একই নাম ও মোবাইল নম্বরের শিক্ষার্থী এই প্রোগ্রামে আগেই ভর্তি আছেন।'
    case 'branch_name_taken':
      return 'এই নামে একটি ব্রাঞ্চ আগেই আছে।'
    case 'branch_code_taken':
      return 'এই ব্রাঞ্চ কোড আগেই ব্যবহার হয়েছে। অন্য কোড দিন বা খালি রাখুন।'
    case 'program_name_taken':
      return 'এই নামে একটি প্রোগ্রাম আগেই আছে।'
    case 'receipt_numbers_exhausted':
      return 'এই ব্রাঞ্চের রসিদ নম্বর শেষ হয়ে গেছে। অ্যাডমিনের সাথে যোগাযোগ করুন।'
    case 'idempotency_key_reused':
      return 'আগের অনুরোধটি সম্ভবত ইতিমধ্যে সেভ হয়েছে। পেজটি রিফ্রেশ করে পেমেন্টের তালিকা দেখে নিন।'
    case 'validation_failed':
      return 'কিছু তথ্য ঠিক নেই। নিচে লাল লেখা ঘরগুলো ঠিক করুন।'
    case 'bad_request':
      return 'অনুরোধটি পড়া যায়নি। ঘরগুলোতে ঠিক ধরনের তথ্য দেওয়া হয়েছে কি না দেখুন।'
    case 'not_found':
      return 'যা খুঁজছেন তা পাওয়া যায়নি। হয়তো লিংকটি ভুল।'
    case 'database_unavailable':
      return 'ডাটাবেস এই মুহূর্তে পাওয়া যাচ্ছে না। কিছুই সেভ হয়নি। একটু পরে আবার চেষ্টা করুন।'
    case 'internal_error':
      return 'সার্ভারে একটি অপ্রত্যাশিত সমস্যা হয়েছে। কিছুই সেভ হয়নি। আবার চেষ্টা করুন; বারবার হলে অ্যাডমিনকে জানান।'
    default:
      if (e.status >= 500) return 'সার্ভারে সমস্যা হয়েছে। একটু পরে আবার চেষ্টা করুন।'
      return e.detail || 'অজানা সমস্যা হয়েছে।'
  }
}

/** A UUID for the Idempotency-Key header. crypto.randomUUID only exists on https/localhost, so fall back. */
export function newRequestKey(): string {
  if (typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function') return crypto.randomUUID()
  const b = new Uint8Array(16)
  crypto.getRandomValues(b)
  b[6] = (b[6] & 0x0f) | 0x40
  b[8] = (b[8] & 0x3f) | 0x80
  const h = Array.from(b, (x) => x.toString(16).padStart(2, '0')).join('')
  return `${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`
}

interface RequestOptions {
  body?: unknown
  idempotencyKey?: string
  signal?: AbortSignal
}

async function request<T>(method: string, path: string, opts: RequestOptions = {}): Promise<T> {
  const headers: Record<string, string> = { Accept: 'application/json' }
  if (opts.body !== undefined) headers['Content-Type'] = 'application/json'
  if (opts.idempotencyKey) headers['Idempotency-Key'] = opts.idempotencyKey

  const timeout = new AbortController()
  const timer = setTimeout(() => timeout.abort(), TIMEOUT_MS)
  opts.signal?.addEventListener('abort', () => timeout.abort())

  let res: Response
  try {
    res = await fetch(`${API_BASE_URL}${path}`, {
      method,
      headers,
      body: opts.body === undefined ? undefined : JSON.stringify(opts.body),
      signal: timeout.signal,
    })
  } catch (err) {
    if (opts.signal?.aborted) throw err
    if (timeout.signal.aborted) throw new ApiError(0, 'timeout', 'The server did not answer in time.')
    throw new ApiError(0, 'network', 'Cannot reach the server.')
  } finally {
    clearTimeout(timer)
  }

  const text = await res.text()
  let data: unknown = undefined
  if (text) {
    try {
      data = JSON.parse(text)
    } catch {
      data = undefined
    }
  }

  if (!res.ok) {
    const p = (data ?? {}) as Record<string, unknown>
    const { code, detail, errors, title, status, type, instance, traceId, ...extra } = p
    void title; void status; void type; void instance; void traceId
    throw new ApiError(
      res.status,
      typeof code === 'string' ? code : res.status === 404 ? 'not_found' : `http_${res.status}`,
      typeof detail === 'string' ? detail : `HTTP ${res.status}`,
      (errors as Record<string, string[]>) ?? {},
      extra,
    )
  }
  return data as T
}

export const api = {
  get: <T>(path: string, signal?: AbortSignal) => request<T>('GET', path, { signal }),
  post: <T>(path: string, body: unknown, idempotencyKey?: string) => request<T>('POST', path, { body, idempotencyKey }),
  patch: <T>(path: string, body: unknown) => request<T>('PATCH', path, { body }),
}

export function toApiError(e: unknown): ApiError {
  if (e instanceof ApiError) return e
  return new ApiError(-1, 'unknown', e instanceof Error ? e.message : String(e))
}
