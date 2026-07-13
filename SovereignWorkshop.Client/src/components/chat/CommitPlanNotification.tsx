import React, { useEffect, useRef } from 'react'
import { useCommitPlanStore, CommitPlanResult } from '../../store/notificationStore'

const SUCCESS_TIMEOUT = 10000

export const CommitPlanNotification: React.FC = () => {
    const { commitPlanResult, clearCommitPlanResult } = useCommitPlanStore()
    const timerRef = useRef<ReturnType<typeof setTimeout> | null>(null)

    useEffect(() => {
        if (!commitPlanResult) return
        if (commitPlanResult.type === 'success') {
            timerRef.current = setTimeout(() => {
                clearCommitPlanResult()
            }, SUCCESS_TIMEOUT)
        }
        return () => {
            if (timerRef.current) clearTimeout(timerRef.current)
        }
    }, [commitPlanResult, clearCommitPlanResult])

    if (!commitPlanResult) return null

    const handleDismiss = () => {
        clearCommitPlanResult()
    }

    if (commitPlanResult.type === 'error') {
        return (
            <div className="toast-notification toast-error">
                <div className="toast-header">
                    <span className="toast-icon">✕</span>
                    <span className="toast-title">Commit Plan Failed</span>
                </div>
                <div className="toast-message">
                    {commitPlanResult.error}
                </div>
                <button className="toast-dismiss" onClick={handleDismiss}>
                    Dismiss
                </button>
            </div>
        )
    }

    return (
        <div className="toast-notification toast-success">
            <div className="toast-header">
                <span className="toast-icon">✓</span>
                <span className="toast-title">Commit Plan Complete</span>
            </div>
            <div className="toast-message">
                <strong>{commitPlanResult.masterObjective}</strong>
                <div className="toast-stats">
                    <span>Milestones: {commitPlanResult.milestoneCount}</span>
                    <span>Steps: {commitPlanResult.stepCount}</span>
                    <span>Grounded: {commitPlanResult.isGrounded ? 'Yes' : 'No'}</span>
                </div>
            </div>
            <button className="toast-dismiss" onClick={handleDismiss}>
                Dismiss
            </button>
        </div>
    )
}
