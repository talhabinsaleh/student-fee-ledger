import { createContext, useContext } from 'react'
import { useQuery } from '@tanstack/react-query'
import { api } from '../api/client'
import type { Branch, Program } from '../api/types'

export function useBranchesQuery() {
  return useQuery({ queryKey: ['branches'], queryFn: ({ signal }) => api.get<Branch[]>('/branches', signal) })
}

export function useProgramsQuery() {
  return useQuery({ queryKey: ['programs'], queryFn: ({ signal }) => api.get<Program[]>('/programs', signal) })
}

export interface BranchState {
  branches: Branch[]
  branch: Branch | null
  setBranchId: (id: number) => void
  isLoading: boolean
  error: unknown
}

export const BranchContext = createContext<BranchState | null>(null)

/** The cashier's selected branch (the dropdown at the top). Payments are taken in its name. */
export function useBranch(): BranchState {
  const v = useContext(BranchContext)
  if (!v) throw new Error('useBranch must be used inside <BranchProvider>')
  return v
}
