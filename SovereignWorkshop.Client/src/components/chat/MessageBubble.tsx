import React, { useState } from 'react'
import type { UiMessage } from '../../types/chat'
import ReactMarkdown from 'react-markdown'
import remarkGfm from 'remark-gfm'
import rehypeHighlight from 'rehype-highlight'
import 'highlight.js/styles/atom-one-dark.css'
import { Pencil, Trash2, RefreshCw } from 'lucide-react'
import styles from './MessageBubble.module.css'
import { ThinkBubble } from './ThinkBubble'

interface ParsedToolMessage {
    toolName: string
    arguments?: string
    result?: string
}

/**
 * Fix LLM-generated code fences where the language identifier and code content
 * are on the same line (no newline between them).
 * e.g. "```css.messageBubble { ... }" → "```css\n.messageBubble { ... }"
 */
function normalizeCodeFences(markdown: string): string {
    return markdown.replace(
        /(`{3,})([a-zA-Z0-9_+\-]*)(([^a-zA-Z0-9_+\-`\n].*))/g,
        (_match, ticks, lang, content) => {
            if (!content.trim()) {
                return _match;
            }
            return ticks + lang + '\n' + content;
        }
    );
}

function parseToolMessage(text: string): ParsedToolMessage | null {
    const lines = text.split('\n').map(l => l.trim()).filter(Boolean)
    let toolName = ''
    let arguments_: string | undefined
    let result: string | undefined

    for (const line of lines) {
        if (!toolName && line.startsWith('Tool:')) {
            toolName = line.slice(5).trim()
        } else if (line.startsWith('Arguments:')) {
            arguments_ = line.slice(10).trim()
        } else if (line.startsWith('Result:')) {
            result = line.slice(7).trim()
        }
    }

    return toolName ? { toolName, arguments: arguments_, result } : null
}

interface MessageBubbleProps {
    msg: UiMessage
    onEdit?: (msgId: string, newText: string) => void
    onDelete?: (msgId: string) => void
    onRegenerate?: (msgId: string) => void
}

export const MessageBubble: React.FC<MessageBubbleProps> = React.memo(({ msg, onEdit, onDelete, onRegenerate }) => {
    const [isEditing, setIsEditing] = useState(false)
    const [editText, setEditText] = useState(msg.text ?? '')
    const [toolExpanded, setToolExpanded] = useState(false)

    const isUser = msg.role === 'user'
    const isAssistant = msg.role === 'assistant'
    const isSystem = msg.role === 'system'
    const isError = msg.role === 'error'
    const isDiagnostics = msg.role === 'diagnostics'
    const isNotification = msg.role === 'notification'
    const isTool = msg.role === 'tool'

    const parsedTool = isTool ? parseToolMessage(msg.text ?? '') : null
    const hasToolDetails = parsedTool !== null && (parsedTool.arguments || parsedTool.result)

    const isThinking = msg.role === 'assistant' && (
        msg.id.startsWith('thinking-') ||
        (msg.isTransient === true && (!msg.text || msg.text.length === 0))
    )

    const roleClass = styles[`role-${msg.role}`] ?? ''

    const handleSaveEdit = () => {
        if (editText.trim().length === 0) {
            setIsEditing(false)
            return
        }
        onEdit?.(msg.id, editText.trim())
        setIsEditing(false)
    }

    const handleCancelEdit = () => {
        setEditText(msg.text ?? '')
        setIsEditing(false)
    }

    const handleDelete = () => {
        if (window.confirm('Delete this message and the assistant response?')) {
            onDelete?.(msg.id)
        }
    }

    const handleKeyDown = (e: React.KeyboardEvent<HTMLTextAreaElement>) => {
        if (e.key === 'Enter' && e.ctrlKey) {
            e.preventDefault()
            handleSaveEdit()
        } else if (e.key === 'Escape') {
            handleCancelEdit()
        }
    }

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
            <div className={styles.headerRow}>
                <div className={styles.headerLabel}>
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
                {(isUser || isAssistant) && !isThinking && (onDelete || onEdit) && (
                    <div className={styles.actionButtons}>
                        <button
                            className={styles.actionBtn}
                            title="Edit message"
                            onClick={() => { setEditText(msg.text ?? ''); setIsEditing(true) }}
                        >
                            <Pencil size={13} />
                        </button>
                        {isUser && (
                            <button
                                className={[styles.actionBtn, styles.deleteBtn].join(' ')}
                                title="Delete message and response"
                                onClick={handleDelete}
                            >
                                <Trash2 size={13} />
                            </button>
                        )}
                        {isAssistant && onRegenerate && (
                            <button
                                className={styles.actionBtn}
                                title="Regenerate response"
                                onClick={() => onRegenerate?.(msg.id)}
                            >
                                <RefreshCw size={13} />
                            </button>
                        )}
                    </div>
                )}
            </div>

            {msg.thinkingContent && (
                <ThinkBubble text={msg.thinkingContent} />
            )}
            <div className={styles.markdownContent} style={{ marginTop: 8, lineHeight: 1.45 }}>
                {isThinking ? (
                    <div className={styles.loadingDots}>Generating response...</div>
                ) : isEditing ? (
                    <div className={styles.editContainer}>
                        <textarea
                            className={styles.editTextarea}
                            value={editText}
                            onChange={(e) => setEditText(e.target.value)}
                            onKeyDown={handleKeyDown}
                            autoFocus
                            rows={Math.max(3, (editText.match(/\n/g) || []).length + 1)}
                        />
                        <div className={styles.editActions}>
                            <button className={styles.saveBtn} onClick={handleSaveEdit}>Save</button>
                            <button className={styles.cancelBtn} onClick={handleCancelEdit}>Cancel</button>
                        </div>
                    </div>
                ) : isTool && parsedTool ? (
                    <div>
                        <div className={styles.toolHeader}>
                            <span className={styles.toolName}>{parsedTool.toolName}</span>
                            {hasToolDetails && (
                                <button
                                    className={styles.toolToggle}
                                    onClick={() => setToolExpanded(!toolExpanded)}
                                    title={toolExpanded ? "Collapse details" : "Expand details"}
                                >
                                    {toolExpanded ? '\u25B2' : '\u25BC'}
                                </button>
                            )}
                        </div>
                        {hasToolDetails && toolExpanded && (
                            <div className={styles.toolDetails}>
                                {parsedTool.arguments && (
                                    <div className={styles.toolDetailBlock}>
                                        <span className={styles.toolDetailLabel}>Arguments:</span>
                                        <pre className={styles.toolDetailContent}>{parsedTool.arguments}</pre>
                                    </div>
                                )}
                                {parsedTool.result && (
                                    <div className={styles.toolDetailBlock}>
                                        <span className={styles.toolDetailLabel}>Result:</span>
                                        <pre className={styles.toolDetailContent}>{parsedTool.result}</pre>
                                    </div>
                                )}
                            </div>
                        )}
                    </div>
                ) : (
                    renderMarkdownOrPre(msg.text ?? '')
                )}
            </div>
        </div>
    )

    function renderMarkdownOrPre(content: string | null) {
        let contentStr = content ?? '';

        const looksLikeJson = contentStr.trim().startsWith('{') || contentStr.trim().startsWith('[')
        if (looksLikeJson) {
            return <pre style={{ whiteSpace: 'pre-wrap', fontFamily: 'monospace', fontSize: 12 }}>{contentStr}</pre>
        }

        return (
            <ReactMarkdown
                remarkPlugins={[remarkGfm]}
                rehypePlugins={[[rehypeHighlight, { autoDetect: true }]]}
                skipHtml={true}
            >
                {normalizeCodeFences(contentStr)}
            </ReactMarkdown>
        )
    }
}, (prev, next) => {
    // Only skip rendering if the message reference hasn't changed at all
    return prev.msg === next.msg;
});
