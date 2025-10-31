import React from 'react'
import type { UiMessage } from '../types/chat'
import ReactMarkdown from 'react-markdown'
import remarkGfm from 'remark-gfm'
import rehypeHighlight from 'rehype-highlight'

export const MessageBubble: React.FC<{ msg: UiMessage }> = ({ msg }) => {
    const isUser = msg.role === 'user'
    const isSystem = msg.role === 'system'
    const isDeveloper = msg.role === 'developer'
        // Only consider "thinking" placeholders for assistant messages.
        const isThinking = msg.role === 'assistant' && (msg.id.startsWith('thinking-') || msg.text.trim().toLowerCase().includes('thinking'))
    return (
        <div className={`message-bubble mb-3 p-3 rounded ${isUser ? 'from-user' : isSystem ? 'from-system' : 'from-ghost'} ${isThinking ? 'thinking' : ''}`}
             role="article"
             aria-label={`${msg.role} message`}
        >
            <div style={{ fontSize: 12, color: 'rgba(255,255,255,0.65)' }}>{isUser ? 'You' : isSystem ? 'System' : isDeveloper ? 'Developer' : (msg.role === 'assistant' && msg.raw?.ghostIdentity) ? msg.raw.ghostIdentity : 'Ghost'}</div>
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
