import React from 'react'
import type { UiMessage } from '../types/chat'
import ReactMarkdown from 'react-markdown'
import remarkGfm from 'remark-gfm'
import rehypeHighlight from 'rehype-highlight'
import styles from './MessageBubble.module.css'

export const MessageBubble: React.FC<{ msg: UiMessage }> = ({ msg }) => {
    const isUser = msg.role === 'user'
    const isSystem = msg.role === 'system'

    // Determine thinking state:
    // - explicit placeholder messages use an id prefix "thinking-" (kept by client when streaming)
    // - or when message is transient and has no text yet (true in-progress)
    const isThinking = msg.role === 'assistant' && (
        msg.id.startsWith('thinking-') ||
        (msg.isTransient === true && (!msg.text || msg.text.trim().length === 0))
    )

    // Build role-specific class for styling (e.g. .role-error, .role-tool, .role-notification, .role-diagnostics)
    const roleClass = styles[`role-${msg.role}`] ?? ''

    return (
        <div
            className={[
                styles.messageBubble,
                'mb-3',
                'p-3',
                'rounded',
                isUser ? styles.fromUser : isSystem ? styles.fromSystem : styles.fromGhost,
                isThinking ? styles.thinking : '',
                roleClass
            ].join(' ')}
            role="article"
            aria-label={`${msg.role} message`}
        >
            <div className={styles.headerLabel}>
                { /* Use displayName (mapper) or fallback to ghostIdentity/raw */ }
                {(msg as any).displayName ?? (msg.ghostIdentity ?? (isUser ? 'Founder' : isSystem ? 'System' : 'Ghost'))}
            </div>

            <div style={{ marginTop: 8, whiteSpace: 'pre-wrap', lineHeight: 1.45 }}>
                {isThinking ? (
                    <em style={{ opacity: 0.9 }}>
                        Thinking
                        <span className="dots" aria-hidden>…</span>
                    </em>
                ) : (
                    <ReactMarkdown
                        remarkPlugins={[remarkGfm]}
                        rehypePlugins={[rehypeHighlight]}
                    >
                        {msg.text}
                    </ReactMarkdown>
                )}
            </div>
        </div>
    )
}