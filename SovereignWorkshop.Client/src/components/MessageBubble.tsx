import React from 'react'
import type { UiMessage } from '../types/chat'
import ReactMarkdown from 'react-markdown'
import remarkGfm from 'remark-gfm'
import rehypeHighlight from 'rehype-highlight'
import styles from './MessageBubble.module.css'
import { ThinkBubble } from './ThinkBubble'

export const MessageBubble: React.FC<{ msg: UiMessage }> = ({ msg }) => {
    const isUser = msg.role === 'user'
    const isAssistant = msg.role === 'assistant'
    const isSystem = msg.role === 'system'
    const isError = msg.role === 'error'
    const isDiagnostics = msg.role === 'diagnostics'
    const isNotification = msg.role === 'notification'
    const isTool = msg.role === 'tool'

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
                {(msg as any).displayName ?? (msg.ghostIdentity ??
                    (
                        isUser ? 'Founder' :
                            isAssistant ? msg.displayName ?? msg.ghostIdentity :
                                isSystem ? 'System' :
                                    isError ? 'Error' :
                                        isDiagnostics ? 'Diagnostics' :
                                            isNotification ? 'Notification' :
                                                isTool ? 'Tool' : 'Unknown'))}
            </div>

            <div style={{ marginTop: 8, whiteSpace: 'pre-wrap', lineHeight: 1.45 }}>
                {/*
                    New behavior:
                    - If msg.text contains an embedded analysis block (analysis tags), render it in ThinkBubble
                      and render the final assistant content in the main markdown area.
                    - Otherwise render as before.
                */}
                {(() => {
                    const rawText = msg.text ?? ''
                    // pattern markers used by the model template
                    const analysisStart = '<|start|>assistant<|channel|>analysis<|message|>'
                    const analysisEnd = '<|end|>'
                    const finalStart = '<|start|>assistant<|channel|>final<|message|>'
                    // find analysis block
                    const aStartIdx = rawText.indexOf(analysisStart)
                    const aEndIdx = rawText.indexOf(analysisEnd, aStartIdx >= 0 ? aStartIdx : 0)
                    const fStartIdx = rawText.indexOf(finalStart, (aEndIdx >= 0 ? aEndIdx : 0))

                    if (aStartIdx >= 0 && aEndIdx > aStartIdx && fStartIdx >= 0) {
                        const analysisContent = rawText.substring(aStartIdx + analysisStart.length, aEndIdx).trim()
                        const finalContent = rawText.substring(fStartIdx + finalStart.length).trim()
                        return (
                            <>
                                <ThinkBubble text={analysisContent} />
                                {renderMarkdownOrPre(finalContent)}
                            </>
                        )
                    }

                    // legacy: sometimes responses contain only analysis or only final; handle both gracefully
                    if (aStartIdx >= 0 && aEndIdx > aStartIdx && fStartIdx === -1) {
                        const analysisContent = rawText.substring(aStartIdx + analysisStart.length, aEndIdx).trim()
                        return (
                            <>
                                <ThinkBubble text={analysisContent} />
                                {renderMarkdownOrPre('')}
                            </>
                        )
                    }

                    // fallback: normal rendering path
                    return renderMarkdownOrPre(rawText)
                })()}
            </div>
        </div>
    )
    
    // local helper to avoid duplicating markdown rendering logic
    function renderMarkdownOrPre(content: string | null) {
        let contentStr = ''
        try {
            if (content == null) contentStr = ''
            else if (typeof content === 'string') contentStr = content
            else contentStr = JSON.stringify(content)
        } catch {
            contentStr = typeof content === 'string' ? content ?? '' : JSON.stringify(content)
        }

        const looksLikeJson = contentStr.trim().startsWith('{') || contentStr.trim().startsWith('[')
        if (looksLikeJson) {
            return <pre style={{ whiteSpace: 'pre-wrap', fontFamily: 'monospace', fontSize: 13 }}>{contentStr}</pre>
        }

        return (
            <ReactMarkdown
                remarkPlugins={[remarkGfm]}
                rehypePlugins={[rehypeHighlight]}
            >
                {contentStr}
            </ReactMarkdown>
        )
    }
}