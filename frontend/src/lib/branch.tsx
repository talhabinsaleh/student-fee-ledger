import { useMemo, useState, type ReactNode } from 'react'
import { BranchContext, useBranchesQuery, type BranchState } from './queries'

const STORAGE_KEY = 'fee-ledger.branchId'

/** Holds the cashier's branch, chosen from the dropdown at the top and remembered on this computer. */
export function BranchProvider({ children }: { children: ReactNode }) {
  const q = useBranchesQuery()
  const [branchId, setBranchIdState] = useState<number | null>(() => {
    const saved = Number(localStorage.getItem(STORAGE_KEY))
    return Number.isFinite(saved) && saved > 0 ? saved : null
  })

  const value = useMemo<BranchState>(() => {
    const branches = q.data ?? []
    // If nothing valid is saved and there is exactly one branch, it is obviously the one.
    const branch = branches.find((b) => b.id === branchId) ?? (branches.length === 1 ? branches[0] : null)
    return {
      branches,
      branch,
      setBranchId: (id) => {
        localStorage.setItem(STORAGE_KEY, String(id))
        setBranchIdState(id)
      },
      isLoading: q.isLoading,
      error: q.error,
    }
  }, [q.data, q.isLoading, q.error, branchId])

  return <BranchContext.Provider value={value}>{children}</BranchContext.Provider>
}
