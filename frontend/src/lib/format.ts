// Every date/time on screen is Bangladesh time (Asia/Dhaka), whatever timezone the cashier's computer is set to.
// We never use the browser's local timezone for display or for "today".

export const DHAKA_TZ = 'Asia/Dhaka'

const moneyFmt = new Intl.NumberFormat('en-IN', { maximumFractionDigits: 0 })

/** 123456 → "৳1,23,456" (Bangladeshi lakh grouping). */
export function formatMoney(n: number): string {
  const sign = n < 0 ? '−' : ''
  return `${sign}৳${moneyFmt.format(Math.abs(n))}`
}

const dateTimeFmt = new Intl.DateTimeFormat('en-GB', {
  timeZone: DHAKA_TZ, day: '2-digit', month: 'short', year: 'numeric', hour: 'numeric', minute: '2-digit', hour12: true,
})
const dateFmt = new Intl.DateTimeFormat('en-GB', { timeZone: DHAKA_TZ, day: '2-digit', month: 'short', year: 'numeric' })
const timeFmt = new Intl.DateTimeFormat('en-GB', { timeZone: DHAKA_TZ, hour: 'numeric', minute: '2-digit', hour12: true })

/** "12 Dec 2026, 10:30 am" in Dhaka time. */
export function formatDateTime(iso: string): string {
  return dateTimeFmt.format(new Date(iso))
}
export function formatDate(iso: string): string {
  return dateFmt.format(new Date(iso))
}
export function formatTime(iso: string): string {
  return timeFmt.format(new Date(iso))
}

/** "2026-12-12" → "12 Dec 2026" without any timezone shift. */
export function formatDay(day: string): string {
  const [y, m, d] = day.split('-').map(Number)
  return new Intl.DateTimeFormat('en-GB', { timeZone: 'UTC', day: '2-digit', month: 'short', year: 'numeric', weekday: 'short' })
    .format(new Date(Date.UTC(y, m - 1, d)))
}

function dhakaParts(date: Date): Record<string, string> {
  const parts = new Intl.DateTimeFormat('en-CA', {
    timeZone: DHAKA_TZ, year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hourCycle: 'h23',
  }).formatToParts(date)
  return Object.fromEntries(parts.map((p) => [p.type, p.value]))
}

/** Today's date in Dhaka as YYYY-MM-DD. */
export function todayInDhaka(now: Date = new Date()): string {
  const p = dhakaParts(now)
  return `${p.year}-${p.month}-${p.day}`
}

/** Current Dhaka wall-clock time as "YYYY-MM-DDTHH:mm", for <input type="datetime-local">. */
export function nowDhakaInput(now: Date = new Date()): string {
  const p = dhakaParts(now)
  return `${p.year}-${p.month}-${p.day}T${p.hour}:${p.minute}`
}

/** "2026-12-12T10:30" typed by the cashier (Dhaka wall-clock) → "2026-12-12T10:30:00+06:00". */
export function dhakaInputToIso(value: string): string {
  return `${value.length === 16 ? `${value}:00` : value}+06:00`
}

/** Adds days to a YYYY-MM-DD string (pure calendar maths, no timezone involved). */
export function addDays(day: string, delta: number): string {
  const [y, m, d] = day.split('-').map(Number)
  const t = new Date(Date.UTC(y, m - 1, d + delta))
  return t.toISOString().slice(0, 10)
}

/** Mirrors the backend rule: round(total × percent ÷ 100) with .5 going up. Preview only; the server decides. */
export function previewDiscount(totalFee: number, percent: number): number {
  // Work in hundredths of a percent as integers to avoid floating-point surprises (e.g. 0.29).
  const hundredths = Math.round(percent * 100)
  const numerator = totalFee * hundredths // exact for realistic fees
  const q = Math.floor(numerator / 10000)
  const r = numerator - q * 10000
  return r * 2 >= 10000 ? q + 1 : q
}

/**
 * Same rule as the server: split the total discount across courses in proportion to their fees (largest remainder,
 * ties to the earlier course), so the course shares always add up exactly to the total. Integer maths only.
 */
export function splitDiscount(fees: number[], totalDiscount: number): number[] {
  const totalFee = fees.reduce((a, b) => a + b, 0)
  if (totalFee === 0 || totalDiscount === 0) return fees.map(() => 0)
  const parts = fees.map((f) => Math.floor((f * totalDiscount) / totalFee))
  const rem = fees.map((f) => (f * totalDiscount) % totalFee)
  let left = totalDiscount - parts.reduce((a, b) => a + b, 0)
  const order = fees.map((_, i) => i).sort((a, b) => rem[b] - rem[a] || a - b)
  for (const i of order) { if (left-- <= 0) break; parts[i]++ }
  return parts
}

/** Bangla digits → ASCII digits, so "০১৭১২…" typed on a Bangla keyboard works. */
export function asciiDigits(s: string): string {
  return s.replace(/[০-৯]/g, (c) => String(c.charCodeAt(0) - 0x09e6))
}

export function isValidBdMobile(input: string): boolean {
  let d = asciiDigits(input).replace(/[\s\-()+]/g, '')
  if (d.startsWith('880') && d.length === 13) d = d.slice(2)
  return /^01[3-9]\d{8}$/.test(d)
}
