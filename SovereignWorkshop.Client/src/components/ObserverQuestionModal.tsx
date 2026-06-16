import React, { useState, useEffect, useRef } from 'react'
import { useNotificationStore } from '../store/notificationStore'
import { getHub } from '../services/hub'

const SKIP_FALLBACK = "Proceed with your best judgment. No additional context needed."

export const ObserverQuestionModal: React.FC = () => {
    const { pendingQuestion, clearPendingQuestion } = useNotificationStore()
    const [answer, setAnswer] = useState('')
    const textareaRef = useRef<HTMLTextAreaElement>(null)

    useEffect(() => {
        if (pendingQuestion) {
            setAnswer('')
            setTimeout(() => textareaRef.current?.focus(), 100)
        }
    }, [pendingQuestion])

    if (!pendingQuestion) return null

    const sendAnswer = async (text: string) => {
        try {
            await getHub()?.invoke('AnswerObserverQuestion', text)
        } catch (err) {
            console.error('[ObserverQuestionModal] Failed to send answer:', err)
        } finally {
            clearPendingQuestion()
        }
    }

    const handleSubmit = () => {
        sendAnswer(answer.trim() || SKIP_FALLBACK)
    }

    const handleSkip = () => {
        sendAnswer(SKIP_FALLBACK)
    }

    const handleKeyDown = (e: React.KeyboardEvent) => {
        if (e.key === 'Enter' && !e.shiftKey) {
            e.preventDefault()
            handleSubmit()
        } else if (e.key === 'Escape') {
            handleSkip()
        }
    }

    return (
        <div className="modal-backdrop observer-question-backdrop">
            <div className="modal-content observer-question-modal">
                <div className="observer-question-header">
                    <span className="observer-question-icon" title="Observer">🔍</span>
                    <h2>Observer Question</h2>
                </div>
                <p className="observer-question-subtitle">
                    The Observer is grounding the plan against the codebase and needs your input.
                </p>

                <div className="observer-question-text">
                    {pendingQuestion}
                </div>

                <textarea
                    ref={textareaRef}
                    className="observer-question-textarea"
                    placeholder="Type your answer..."
                    value={answer}
                    onChange={(e) => setAnswer(e.target.value)}
                    onKeyDown={handleKeyDown}
                    rows={4}
                />

                <div className="observer-question-actions">
                    <button className="observer-btn-submit" onClick={handleSubmit}>
                        Submit
                    </button>
                    <button className="observer-btn-skip" onClick={handleSkip}>
                        Skip
                    </button>
                </div>
            </div>
        </div>
    )
}
