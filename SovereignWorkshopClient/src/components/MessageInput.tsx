import React, {useEffect, useRef, useState } from 'react'

type Props = {
    onSend: (text: string) => Promise<void> | void
    onPickFiles?: (files: FileList) => void
    disabled?: boolean
}

export const MessageInput: React.FC<Props> = ({ onSend, onPickFiles, disabled }) => {
    const [text, setText] = useState('')
    const fileRef = useRef<HTMLInputElement | null>(null)
    const textareaRef = useRef<HTMLTextAreaElement | null>(null)

    const submit = async () => {
        if (!text.trim()) return
        try {
            await onSend(text)
            setText('')
        } catch (e) {
            console.error('send failed', e)
        }
    }

    const pickFiles = () => {
        fileRef.current?.click()
    }

    // Keyboard handling:
    // - Enter => newline
    // - Shift+Enter => newline
    // - Ctrl+Enter => send (Linux/Windows)
    useEffect(() => {
        const el = textareaRef.current
        if (!el) return
        const onKeyDown = (e: KeyboardEvent) => {
                if (e.ctrlKey && e.key === 'Enter') {
                    e.preventDefault()
                    void submit()
                }
                // Allow Enter/Shift+Enter to insert newline naturally (do nothing)
            }
            el.addEventListener('keydown', onKeyDown)
            return () => el.removeEventListener('keydown', onKeyDown)
        }, [text, disabled])

        return (
        <div className="p-3 border-t message-input" style={{ borderTop: '1px solid rgba(255,255,255,0.03)' }}>
            <div style={{ display: 'flex', gap: 10, alignItems: 'flex-end' }}>
                <textarea
                    className="flex-1 p-3 rounded"
                    rows={3}
                    placeholder="Enter your message..."
                    value={text}
                    onChange={(e) => setText(e.target.value)}
                    disabled={disabled}
                    style={{ background: '#0f1113', color: '#e6eef8', border: '1px solid rgba(255,255,255,0.03)', borderRadius: 8 }}
                />
                <div className="kbd-hint" aria-hidden>Ctrl+Enter to send</div>
                <div style={{ display: 'flex', flexDirection: 'column', gap: 8 }}>
                    <button onClick={pickFiles} disabled={disabled} className="px-3 py-2" style={{ background: 'rgba(255,255,255,0.03)', color: '#e6eef8', borderRadius: 6 }}>Attach
                    </button>
                </div>
                <input ref={fileRef} type="file" hidden onChange={(e) => onPickFiles?.(e.target.files!)} />
            </div>
        </div>
    )
}

