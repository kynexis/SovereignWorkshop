import { create } from 'zustand'

export interface CommitPlanSuccessData {
    type: 'success'
    blueprintId: string
    masterObjective: string
    isGrounded: boolean
    milestoneCount: number
    stepCount: number
}

export interface CommitPlanErrorData {
    type: 'error'
    error: string
}

export type CommitPlanResult = CommitPlanSuccessData | CommitPlanErrorData

export interface CommitPlanNotificationState {
    commitPlanResult: CommitPlanResult | null
    setCommitPlanResult: (result: CommitPlanResult) => void
    clearCommitPlanResult: () => void
}

export const useCommitPlanStore = create<CommitPlanNotificationState>((set) => ({
    commitPlanResult: null,
    setCommitPlanResult: (result) => set({ commitPlanResult: result }),
    clearCommitPlanResult: () => set({ commitPlanResult: null }),
}))
