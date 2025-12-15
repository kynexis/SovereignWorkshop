import React, { useState } from 'react'
import styles from './MessageBubble.module.css'

export const ThinkBubble: React.FC<{ text: string }> = ({ text }) => {
    const [open, setOpen] = useState(false)
    const preview = text.length > 200 ? text.substring(0, 200) + '…' : text

    return (
        <div className={styles.thinkWrapper} style={{ marginBottom: 8 }}>
            <button
                type="button"
                aria-expanded={open}
                className={styles.thinkToggle}
                onClick={() => setOpen(o => !o)}
            >
                {open ? 'Hide reasoning' : 'Show reasoning'}
            </button>

            <div
                className={styles.thinkContent}
                style={{
                    maxHeight: open ? 400 : 36,
                    overflow: 'hidden',
                    transition: 'max-height 180ms ease'
                }}
                aria-hidden={!open}
            >
                <pre style={{ whiteSpace: 'pre-wrap', fontFamily: 'monospace', fontSize: 13, margin: 0 }}>
                    {open ? text : preview}
                </pre>
            </div>
        </div>
    )
}