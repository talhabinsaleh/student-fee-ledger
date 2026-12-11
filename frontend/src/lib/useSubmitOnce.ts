import { useCallback, useEffect, useRef, useState } from 'react'
import { ApiError, newRequestKey, toApiError } from '../api/client'

/**
 * Protects money actions from double clicks and retries.
 *  - A ref (not state) blocks a second call in the same tick, before React has even re-rendered the disabled button.
 *  - Every submission carries an Idempotency-Key. The key is kept until the server gives a definite answer, so if the
 *    network drops after the server saved the payment, pressing the button again returns the SAME receipt instead of
 *    taking the money twice. After a success the key is renewed for the next, genuinely new, submission.
 */
export function useSubmitOnce() {
  const inFlight = useRef(false)
  const key = useRef<string>(newRequestKey())
  const [pending, setPending] = useState(false)
  const [error, setError] = useState<ApiError | null>(null)

  const run = useCallback(async <T,>(fn: (idempotencyKey: string) => Promise<T>): Promise<T | undefined> => {
    if (inFlight.current) return undefined
    inFlight.current = true
    setPending(true)
    setError(null)
    try {
      const result = await fn(key.current)
      key.current = newRequestKey()
      return result
    } catch (e) {
      const err = toApiError(e)
      // A 4xx means the server definitely did not save anything with this key: start fresh next time.
      // No response / timeout / 5xx means "unknown": keep the key so a retry cannot duplicate.
      if (err.status >= 400 && err.status < 500) key.current = newRequestKey()
      setError(err)
      return undefined
    } finally {
      inFlight.current = false
      setPending(false)
    }
  }, [])

  const reset = useCallback(() => {
    setError(null)
    key.current = newRequestKey()
  }, [])

  return { run, pending, error, setError, reset }
}

export function useDebounced<T>(value: T, ms = 300): T {
  const [v, setV] = useState(value)
  useEffect(() => {
    const t = setTimeout(() => setV(value), ms)
    return () => clearTimeout(t)
  }, [value, ms])
  return v
}
