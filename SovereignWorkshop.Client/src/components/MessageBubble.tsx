import React from 'react'
import type { UiMessage } from '../types/chat'
import ReactMarkdown from 'react-markdown'
import remarkGfm from 'remark-gfm'
import rehypeHighlight from 'rehype-highlight'
import styles from './MessageBubble.module.css'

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
                {isThinking ? (
                    <em style={{ opacity: 0.9 }}>
                        Thinking
                        <span className="dots" aria-hidden>…</span>
                    </em>
                ) : (
                    (() => {
                        // Defensive guard: ensure we pass a string to ReactMarkdown.
                        // If msg.text appears to be JSON (object/array), try to extract text fields; otherwise stringify safely.
                        let content: string = '';

                        try {
                            if (msg.text == null) {
                                content = '';
                            } else {
                                // If it's already a string, use it.
                                if (typeof msg.text === 'string') {
                                    content = msg.text;
                                } else {
                                    // Non-string (object/array) — try to extract fields
                                    const parsed = msg.text as any;
                                    if (Array.isArray(parsed)) {
                                        // join text fields or stringified parts
                                        content = parsed.map(p => (p && (p.text ?? p.content ?? (typeof p === 'string' ? p : JSON.stringify(p))))).join('\n\n');
                                    } else if (typeof parsed === 'object') {
                                        content = (parsed.text ?? parsed.content ?? JSON.stringify(parsed));
                                    } else {
                                        content = String(parsed);
                                    }
                                }
                            }
                        } catch (e) {
                            // Fallback: stringify
                            content = typeof msg.text === 'string' ? msg.text : JSON.stringify(msg.text);
                        }

                        // If content starts with '{' or '[' and looks like raw JSON, show it as a code block to avoid markdown parsing issues.
                        const looksLikeJson = content.trim().startsWith('{') || content.trim().startsWith('[');
                        if (looksLikeJson) {
                            return <pre style={{ whiteSpace: 'pre-wrap', fontFamily: 'monospace', fontSize: 13 }}>{content}</pre>;
                        }

                        return (
                            <ReactMarkdown
                                remarkPlugins={[remarkGfm]}
                                rehypePlugins={[rehypeHighlight]}
                            >
                                {content}
                            </ReactMarkdown>
                        );
                    })()
                )}
            </div>
        </div>
    )
}