import { describe, expect, it } from 'vitest'
import { addDays, dhakaInputToIso, formatMoney, isValidBdMobile, nowDhakaInput, previewDiscount, splitDiscount, todayInDhaka } from './format'

describe('previewDiscount (mirrors the backend rule)', () => {
  it.each([
    [500, 17.5, 88], // 87.5 → 88
    [500, 17.3, 87], // 86.5 → 87
    [999, 10, 100],
    [1001, 10, 100],
    [100, 0.29, 0],
    [1, 50, 1], // 0.5 → 1
    [1, 49.99, 0],
    [30000, 15, 4500],
    [12345, 100, 12345],
  ])('total %d × %d%% → %d', (total, pct, expected) => {
    expect(previewDiscount(total, pct)).toBe(expected)
  })
})

describe('Dhaka time helpers', () => {
  it('uses the Dhaka calendar day, not the browser timezone', () => {
    // 2026-12-11 18:30 UTC is already 00:30 on the 12th in Dhaka.
    expect(todayInDhaka(new Date('2026-12-11T18:30:00Z'))).toBe('2026-12-12')
    expect(todayInDhaka(new Date('2026-12-11T17:59:00Z'))).toBe('2026-12-11')
  })
  it('formats datetime-local values in Dhaka', () => {
    expect(nowDhakaInput(new Date('2026-12-12T04:05:00Z'))).toBe('2026-12-12T10:05')
  })
  it('sends Dhaka wall-clock input with an explicit +06:00 offset', () => {
    expect(dhakaInputToIso('2026-12-12T10:05')).toBe('2026-12-12T10:05:00+06:00')
  })
  it('adds calendar days across month ends', () => {
    expect(addDays('2026-12-31', 1)).toBe('2027-01-01')
    expect(addDays('2026-03-01', -1)).toBe('2026-02-28')
  })
})

describe('formatting & validation', () => {
  it('formats money with Bangladeshi grouping', () => {
    expect(formatMoney(123456)).toBe('৳1,23,456')
    expect(formatMoney(-500)).toBe('−৳500')
  })
  it.each([
    ['01712345678', true],
    ['+8801712345678', true],
    ['০১৭১২৩৪৫৬৭৮', true],
    ['01212345678', false],
    ['0171234567', false],
  ])('mobile %s valid=%s', (m, ok) => {
    expect(isValidBdMobile(m)).toBe(ok)
  })
})

describe('splitDiscount (matches the server)', () => {
  it('shares add up to the total even where per-course rounding would not', () => {
    expect(splitDiscount([101, 101, 101], 152)).toEqual([51, 51, 50])
    expect(splitDiscount([300, 200], 88)).toEqual([53, 35])
    expect(splitDiscount([12000, 15000, 8000], 5250)).toEqual([1800, 2250, 1200])
    expect(splitDiscount([5000, 0], 500)).toEqual([500, 0])
    expect(splitDiscount([0, 0], 0)).toEqual([0, 0])
  })
})
