import React, { useEffect, useRef, useState, useCallback } from 'react'
import { ClientAttachment } from '../../types/chat'
import EmojiPicker, { EmojiClickData } from 'emoji-picker-react'
import { CommandAutocomplete } from './CommandAutocomplete'
import { matchCommands } from '../../services/commands'

type Props = {
    onSend: (text: string, attachments: ClientAttachment[]) => Promise<void> | void
    onPickFiles?: (attachments: ClientAttachment[]) => void
    disabled?: boolean
}

// Shared helper: convert a File[] into ClientAttachment[] and append them
function createAttachments(files: File[]): ClientAttachment[] {
    return Array.from(files).map((file) => ({
        id: Date.now().toString() + Math.random().toString(36).substring(2),
        file,
        name: file.name,
        size: file.size,
        type: file.type,
    }))
}

export const MessageInput: React.FC<Props> = ({ onSend, onPickFiles, disabled }) => {
    const [text, setText] = useState('')
    const [attachedFiles, setAttachedFiles] = useState<ClientAttachment[]>([])
    const fileRef = useRef<HTMLInputElement | null>(null)
    const textareaRef = useRef<HTMLTextAreaElement | null>(null)
    const [showEmojiPicker, setShowEmojiPicker] = useState(false)
    const [isDragging, setIsDragging] = useState(false)
    const [autocompletePrefix, setAutocompletePrefix] = useState<string | null>(null)
    const autocompleteAnchorRef = useRef<HTMLDivElement | null>(null)

    // Track drag count so we only exit highlight when the last dragleave fires
    const dragCounter = useRef(0)

    const submit = async () => {
        if (!text.trim() && attachedFiles.length === 0) return
        try {
            await onSend(text, attachedFiles)
            setText('')
            setAttachedFiles([])
            setShowEmojiPicker(false)
        } catch (e) {
            console.error('send failed', e)
        }
    }

    const pickFiles = () => {
        fileRef.current?.click()
    }

    // --- File processing (shared by picker, drag, and paste) ---
    const addFiles = useCallback((attachments: ClientAttachment[]) => {
        setAttachedFiles((prev) => [...prev, ...attachments])
        onPickFiles?.(attachments)
    }, [onPickFiles])

    const handleFileChange = (e: React.ChangeEvent<HTMLInputElement>) => {
        if (e.target.files) {
            addFiles(createAttachments(Array.from(e.target.files)))
            e.target.value = '' // Clear so the same file can be re-selected
        }
    }

    const removeAttachment = (id: string) => {
        setAttachedFiles((prev) => prev.filter((att) => att.id !== id))
    }

    // --- Drag & Drop ---
    const handleDragEnter = (e: React.DragEvent) => {
        e.preventDefault()
        e.stopPropagation()
        dragCounter.current++
        setIsDragging(true)
    }

    const handleDragLeave = (e: React.DragEvent) => {
        e.preventDefault()
        e.stopPropagation()
        dragCounter.current--
        if (dragCounter.current === 0) {
            setIsDragging(false)
        }
    }

    const handleDragOver = (e: React.DragEvent) => {
        e.preventDefault()   // Required to allow drop
        e.dataTransfer.dropEffect = 'copy'
    }

    const handleDrop = (e: React.DragEvent) => {
        e.preventDefault()
        e.stopPropagation()
        dragCounter.current = 0
        setIsDragging(false)

        if (e.dataTransfer.files && e.dataTransfer.files.length > 0) {
            addFiles(createAttachments(Array.from(e.dataTransfer.files)))
        }
    }

    // --- Clipboard Paste ---
    useEffect(() => {
        const el = textareaRef.current
        if (!el) return

        const handlePaste = (e: ClipboardEvent) => {
            // Only intercept if the clipboard contains files (e.g. screenshots)
            // Let the browser handle normal text paste naturally.
            if (!e.clipboardData || e.clipboardData.items.length === 0) return

            const files: File[] = []
            for (const item of e.clipboardData.items) {
                const file = item.getAsFile?.()
                if (file) {
                    files.push(file)
                }
            }

            if (files.length > 0) {
                e.preventDefault()   // Don't paste raw binary into the textarea
                addFiles(createAttachments(files))
            }
        }

        el.addEventListener('paste', handlePaste)
        return () => el.removeEventListener('paste', handlePaste)
    }, [addFiles])

    // --- Keyboard handling ---
    useEffect(() => {
        const el = textareaRef.current
        if (!el) return
        const onKeyDown = (e: KeyboardEvent) => {
            if (e.ctrlKey && e.key === 'Enter') {
                e.preventDefault()
                void submit()
            }

            if (autocompletePrefix) {
                if (e.key === 'Tab') {
                    e.preventDefault()
                    const matches = matchCommands(autocompletePrefix)
                    if (matches.length === 1) {
                        acceptAutocomplete(matches[0].name)
                    }
                } else if (e.key === 'Escape') {
                    e.preventDefault()
                    setAutocompletePrefix(null)
                }
            }
        }
        el.addEventListener('keydown', onKeyDown)
        return () => el.removeEventListener('keydown', onKeyDown)
    }, [text, attachedFiles, disabled, autocompletePrefix])

    // --- Command autocomplete ---
    const detectCommandPrefix = (value: string) => {
        // Only trigger when the input starts with "/"
        if (!value.startsWith('/')) {
            if (autocompletePrefix) setAutocompletePrefix(null)
            return
        }
        const words = value.split(/\s+/)
        const lastWord = words[words.length - 1]
        if (lastWord.startsWith('/')) {
            setAutocompletePrefix(lastWord)
        } else {
            if (autocompletePrefix) setAutocompletePrefix(null)
        }
    }

    const acceptAutocomplete = (command: string) => {
        const textarea = textareaRef.current
        if (!textarea) return
        const words = text.split(/\s+/)
        words[words.length - 1] = command
        const newText = words.join(' ')
        setText(newText)
        setAutocompletePrefix(null)
        textarea.focus()
    }

    const handleTextChange = (e: React.ChangeEvent<HTMLTextAreaElement>) => {
        const value = e.target.value
        setText(value)
        detectCommandPrefix(value)
    }

    const onEmojiClick = (emojiData: EmojiClickData) => {
        const { selectionStart, selectionEnd } = textareaRef.current!
        const newText = text.substring(0, selectionStart) + emojiData.emoji + text.substring(selectionEnd)
        setText(newText)
        setShowEmojiPicker(false)
    }

    // Dynamic border style: highlight when dragging files over the input
    const containerBorder = isDragging
        ? '2px dashed #60a5fa'
        : '1px solid rgba(255,255,255,0.03)'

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
            {/* Drop zone: the entire input container accepts drag & drop */}
            <div
                style={{ position: 'relative', display: 'flex', flexDirection: 'column', gap: 8 }}
                onDragEnter={handleDragEnter}
                onDragLeave={handleDragLeave}
                onDragOver={handleDragOver}
                onDrop={handleDrop}
            >
                <div ref={autocompleteAnchorRef} style={{ position: 'relative' }}>
                    <textarea
                        ref={textareaRef}
                        className="flex-1 p-3 rounded"
                        rows={5}
                        placeholder="Enter your message... (type / for commands)"
                        value={text}
                        onChange={handleTextChange}
                        disabled={disabled}
                    style={{
                        width: '100%',
                        background: isDragging ? '#141820' : '#0f1113',
                        color: '#e6eef8',
                        border: containerBorder,
                        borderRadius: 8,
                        paddingBottom: 44,
                        transition: 'background 0.15s, border 0.15s',
                        boxSizing: 'border-box',
                    }}
                />
                {autocompletePrefix && (
                    <CommandAutocomplete
                        anchorRef={autocompleteAnchorRef}
                        prefix={autocompletePrefix}
                        onSelect={acceptAutocomplete}
                        onClose={() => setAutocompletePrefix(null)}
                    />
                )}
            </div>

                {/* Controls row */}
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
                            cursor: 'pointer',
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
                            cursor: 'pointer',
                        }}
                    >
                        😊
                    </button>
                    <input
                        ref={fileRef}
                        type="file"
                        hidden
                        multiple
                        accept="audio/wav,audio/x-wav,audio/*,text/*,image/*,application/pdf" // Ensure audio is highlighted
                        onChange={handleFileChange}
                    />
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