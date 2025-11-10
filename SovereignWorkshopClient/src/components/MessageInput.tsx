import React, { useEffect, useRef, useState } from 'react'
import { ClientAttachment } from '../types/chat'
import EmojiPicker, { EmojiClickData } from 'emoji-picker-react'

type Props = {
    onSend: (text: string, attachments: ClientAttachment[]) => Promise<void> | void
    onPickFiles?: (attachments: ClientAttachment[]) => void
    disabled?: boolean
}

export const MessageInput: React.FC<Props> = ({ onSend, onPickFiles, disabled }) => {
    const [text, setText] = useState('')
    const [attachedFiles, setAttachedFiles] = useState<ClientAttachment[]>([])
    const fileRef = useRef<HTMLInputElement | null>(null)
    const textareaRef = useRef<HTMLTextAreaElement | null>(null)
    const [showEmojiPicker, setShowEmojiPicker] = useState(false)

    const submit = async () => {
        if (!text.trim() && attachedFiles.length === 0) return
        try {
            await onSend(text, attachedFiles)
            setText('')
            setAttachedFiles([])
            setShowEmojiPicker(false) // Close picker after sending
        } catch (e) {
            console.error('send failed', e)
        }
    }

    const pickFiles = () => {
        fileRef.current?.click()
    }

    const handleFileChange = (e: React.ChangeEvent<HTMLInputElement>) => {
        if (e.target.files) {
            const newAttachments: ClientAttachment[] = Array.from(e.target.files).map((file) => ({
                id: Date.now().toString() + Math.random().toString(36).substring(2), // Unique ID
                file,
                name: file.name,
                size: file.size,
                type: file.type,
            }))
            setAttachedFiles((prev) => [...prev, ...newAttachments])
            onPickFiles?.(newAttachments)
            e.target.value = '' // Clear the input so the same file can be selected again
        }
    }

    const removeAttachment = (id: string) => {
        setAttachedFiles((prev) => prev.filter((att) => att.id !== id))
    }

    const onEmojiClick = (emojiData: EmojiClickData) => {
        const { selectionStart, selectionEnd } = textareaRef.current!;
        const newText = text.substring(0, selectionStart) + emojiData.emoji + text.substring(selectionEnd);
        setText(newText);
        setShowEmojiPicker(false);
    };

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
    }, [text, attachedFiles, disabled])

    return (
        <div className="p-3 border-t message-input" style={{ borderTop: '1px solid rgba(255,255,255,0.03)' }}>
            {attachedFiles.length > 0 && (
                <div className="mb-2 p-2 rounded" style={{ background: '#1a1d20', border: '1px solid rgba(255,255,255,0.05)' }}>
                    <h4 className="text-sm text-gray-400 mb-1">Attached Files:</h4>
                    <ul className="list-disc list-inside text-sm text-gray-300">
                        {attachedFiles.map((att) => (
                            <li key={att.id} className="flex justify-between items-center">
                                <span>{att.name} ({Math.round(att.size / 1024)} KB)</span>
                                <button
                                    onClick={() => removeAttachment(att.id)}
                                    className="ml-2 text-red-400 hover:text-red-600 text-xs"
                                    title="Remove attachment"
                                >
                                    &times;
                                </button>
                            </li>
                        ))}
                    </ul>
                </div>
            )}
            {/* Container that visually groups textarea and controls so the controls appear "inside" the input area */}
            <div style={{ position: 'relative', display: 'flex', flexDirection: 'column', gap: 8 }}>
                            <textarea
                                ref={textareaRef}
                                className="flex-1 p-3 rounded"
                                rows={3}
                                placeholder="Enter your message..."
                                value={text}
                                onChange={(e) => setText(e.target.value)}
                                disabled={disabled}
                                style={{ background: '#0f1113', color: '#e6eef8', border: '1px solid rgba(255,255,255,0.03)', borderRadius: 8, paddingBottom: 44 /* leave room for controls row */ }}
                            />

                {/* Controls row shown inside the textarea container (visually) */}
                <div
                    style={{
                        position: 'absolute',
                        right: 12,
                        bottom: 8,
                        display: 'flex',
                        gap: 8,
                        alignItems: 'center',
                        background: 'transparent',
                    }}
                >
                    <button
                        onClick={pickFiles}
                        disabled={disabled}
                        title="Attach file"
                        className="inline-control-btn"
                        style={{
                            width: 26,
                            height: 26,
                            borderRadius: 8,
                            display: 'flex',
                            alignItems: 'center',
                            justifyContent: 'center',
                            color: '#e6eef8',
                            border: 'none',
                            fontSize: 18,
                            lineHeight: 1,
                            cursor: 'pointer'
                        }}
                    >
                        +
                    </button>

                    <button
                        onClick={() => setShowEmojiPicker(!showEmojiPicker)}
                        disabled={disabled}
                        title="Insert emoji"
                        className="inline-control-btn"
                        style={{
                            width: 26,
                            height: 26,
                            borderRadius: 8,
                            display: 'flex',
                            alignItems: 'center',
                            justifyContent: 'center',
                            color: '#e6eef8',
                            border: 'none',
                            fontSize: 18,
                            lineHeight: 1,
                            cursor: 'pointer'
                        }}
                    >
                        😊
                    </button>
                    <input ref={fileRef} type="file" hidden multiple onChange={handleFileChange} />
                </div>
            </div>
            {showEmojiPicker && (
                <div style={{ position: 'absolute', bottom: '100px', right: '10px', zIndex: 1000 }}>
                    <EmojiPicker onEmojiClick={onEmojiClick} />
                </div>
            )}
        </div>

    )
}