import { useEffect, useState } from 'react'
import { formatDate, formatTime } from './format'

export function useDhakaClock() {
  const [now, setNow] = useState(() => new Date())
  useEffect(() => {
    const t = setInterval(() => setNow(new Date()), 15_000)
    return () => clearInterval(t)
  }, [])
  const iso = now.toISOString()
  return { time: formatTime(iso), date: formatDate(iso) }
}
