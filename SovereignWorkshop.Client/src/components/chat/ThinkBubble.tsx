import React, { useState } from 'react'
import styles from './MessageBubble.module.css'

export const ThinkBubble: React.FC<{ text: string, isStreaming?: boolean }> = ({ text, isStreaming = false }) => {
    const [open, setOpen] = useState(false)

    return (
        <div>
            <div style={{ display: 'flex', alignItems: 'center' }}>
                <button
                    type="button"
                    aria-expanded={open}
                    className={styles.thinkToggle}
                    onClick={() => setOpen(o => !o)}
                >
                    {open ? 'Hide Thinking' : 'Thinking'}
                </button>
                {isStreaming && (
                    <span className={styles.thinkStreaming}>
                        Thinking<span className="dots" aria-hidden>…</span>
                    </span>
                )}
            </div>
            <div
                style={{
                    maxHeight: open ? 400 : 0,
                    overflow: 'hidden',
                    transition: 'max-height 180ms ease'
                }}
                aria-hidden={!open}
            >
                <div className={styles.thinkContent}>
                    <pre style={{ whiteSpace: 'pre-wrap', fontFamily: 'inherit', fontSize: 'inherit', margin: 0, paddingTop: 6 }}>
                        {text}
                    </pre>
                </div>
            </div>
        </div>
    )
}