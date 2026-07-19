import React, { useState, useRef, useEffect } from 'react'
import { useChatStore } from '../../store/chatStore'
import { sendObserverAnswer, dismissObserverQuestion } from '../../services/hub'

interface ObserverQuestionModalProps {
    show: boolean
    sessionId: string
    question: string
    onClose: () => void
}

export const ObserverQuestionModal: React.FC<ObserverQuestionModalProps> = ({ show, sessionId, question, onClose }) => {
    const [answer, setAnswer] = useState('')
    const [submitting, setSubmitting] = useState(false)
    const textareaRef = useRef<HTMLTextAreaElement | null>(null)

    useEffect(() => {
        if (show && textareaRef.current) {
            textareaRef.current.focus()
        }
    }, [show])

    const handleSubmit = async () => {
        if (!answer.trim() || submitting) return
        setSubmitting(true)
        try {
            await sendObserverAnswer(sessionId, answer.trim())
            onClose()
        } catch (err) {
            console.error('Failed to submit observer answer:', err)
        } finally {
            setSubmitting(false)
        }
    }

    const handleDismiss = async () => {
        if (submitting) return
        setSubmitting(true)
        try {
            await dismissObserverQuestion(sessionId)
            onClose()
        } catch (err) {
            console.error('Failed to dismiss observer question:', err)
        } finally {
            setSubmitting(false)
        }
    }

    const handleKeyDown = (e: React.KeyboardEvent) => {
        if (e.ctrlKey && e.key === 'Enter') {
            e.preventDefault()
            void handleSubmit()
        }
    }

    const handleBackdropClick = (e: React.MouseEvent) => {
        if (e.target === e.currentTarget) void handleDismiss()
    }

    if (!show) return null

    return (
        <div className="modal-backdrop" onClick={handleBackdropClick}>
            <div className="modal-content" style={{ maxWidth: 560, width: '90%' }}>
                <div className="task-modal-header">
                    <h3 style={{ color: '#f0c040' }}>Observer Question</h3>
                    <button className="task-modal-close" onClick={handleDismiss} disabled={submitting}>&times;</button>
                </div>

                <div className="task-modal-body">
                    <div style={{ marginBottom: 16, padding: 12, background: 'rgba(240,192,64,0.08)', borderRadius: 6, border: '1px solid rgba(240,192,64,0.2)' }}>
                        <p style={{ margin: 0, fontSize: 14, lineHeight: 1.6, color: '#e8d8b0' }}>{question}</p>
                    </div>

                    <div style={{ marginBottom: 12 }}>
                        <label style={{ fontSize: 13, fontWeight: 'bold', display: 'block', marginBottom: 4 }}>
                            Your Answer
                        </label>
                        <textarea
                            ref={textareaRef}
                            value={answer}
                            onChange={(e) => setAnswer(e.target.value)}
                            onKeyDown={handleKeyDown}
                            rows={4}
                            placeholder="Type your answer... (Ctrl+Enter to submit)"
                            disabled={submitting}
                            style={{
                                width: '100%',
                                backgroundColor: '#1e1e1e',
                                color: '#e6eef8',
                                border: '1px solid #444',
                                borderRadius: 4,
                                padding: 8,
                                fontSize: 13,
                                fontFamily: 'inherit',
                                resize: 'vertical',
                                boxSizing: 'border-box'
                            }}
                        />
                    </div>
                </div>

                <div className="task-modal-footer" style={{ display: 'flex', justifyContent: 'flex-end', gap: 8 }}>
                    <button
                        onClick={handleDismiss}
                        disabled={submitting}
                        style={{
                            backgroundColor: 'transparent',
                            color: '#999',
                            border: '1px solid #444',
                            padding: '6px 16px',
                            borderRadius: 4,
                            cursor: submitting ? 'not-allowed' : 'pointer'
                        }}
                    >
                        Skip
                    </button>
                    <button
                        onClick={handleSubmit}
                        disabled={submitting || !answer.trim()}
                        style={{
                            backgroundColor: submitting || !answer.trim() ? '#95a5a6' : '#f0c040',
                            color: submitting || !answer.trim() ? '#666' : '#1a1a2e',
                            border: 'none',
                            padding: '6px 16px',
                            borderRadius: 4,
                            cursor: submitting || !answer.trim() ? 'not-allowed' : 'pointer',
                            fontWeight: 'bold'
                        }}
                    >
                        {submitting ? 'Sending...' : 'Answer'}
                    </button>
                </div>
            </div>
        </div>
    )
}
