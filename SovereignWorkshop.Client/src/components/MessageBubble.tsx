import React from 'react'
import type { UiMessage } from '../types/chat'
import ReactMarkdown from 'react-markdown'
import remarkGfm from 'remark-gfm'
import rehypeHighlight from 'rehype-highlight'
import styles from './MessageBubble.module.css'
import { ThinkBubble } from './ThinkBubble'
import { useChatStore } from '../store/chatStore'

export const MessageBubble: React.FC<{ msg: UiMessage }> = React.memo(({ msg }) => {
    const isUser = msg.role === 'user'
    const isAssistant = msg.role === 'assistant'
    const isSystem = msg.role === 'system'
    const isError = msg.role === 'error'
    const isDiagnostics = msg.role === 'diagnostics'
    const isNotification = msg.role === 'notification'
    const isTool = msg.role === 'tool'


    // Determine thinking state: Is it a stream placeholder with NO content yet?
    const isThinking = msg.role === 'assistant' && (
        msg.id.startsWith('thinking-') ||
        (msg.isTransient === true && (!msg.text || msg.text.length === 0))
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
                {isThinking ? (
                    <div className={styles.loadingDots}>Generating response...</div>
                ) : (
                    renderMarkdownOrPre(msg.text ?? '')
                )}
            </div>
        </div>
    )

    // local helper to avoid duplicating markdown rendering logic
    function renderMarkdownOrPre(content: string | null) {
        let contentStr = content ?? '';

        const looksLikeJson = contentStr.trim().startsWith('{') || contentStr.trim().startsWith('[')
        if (looksLikeJson) {
            return <pre style={{ whiteSpace: 'pre-wrap', fontFamily: 'monospace', fontSize: 13 }}>{contentStr}</pre>
        }

        return (
            <ReactMarkdown
                remarkPlugins={[remarkGfm]}
                rehypePlugins={[rehypeHighlight]}
                // Disabling expensive features during active streaming can help if lag persists
                skipHtml={true}
            >
                {contentStr}
            </ReactMarkdown>
        )
    }
}, (prev, next) => {
    // Custom comparison: Only re-render if the text or ID changed
    return prev.msg.text === next.msg.text && prev.msg.id === next.msg.id;
});