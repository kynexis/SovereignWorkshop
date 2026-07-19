import React, { useEffect, useRef } from 'react'
import { MessageBubble } from './MessageBubble'
import { useSettingsStore } from '../../store/settingsStore'
import { UiMessage } from '../../types/chat'

interface ChatWindowProps {
    messages: UiMessage[];
    onEditMessage?: (msgId: string, newText: string) => void;
    onDeleteMessage?: (msgId: string) => void;
    onRegenerateMessage?: (msgId: string) => void;
}

export const ChatWindow: React.FC<ChatWindowProps> = ({ messages, onEditMessage, onDeleteMessage, onRegenerateMessage }) => {
    const { developerMode } = useSettingsStore()
    const scrollRef = useRef<HTMLDivElement>(null)

    useEffect(() => {
        if (scrollRef.current) {
            scrollRef.current.scrollTop = scrollRef.current.scrollHeight
        }
    }, [messages])

    return (
        <div className="chat-window flex-grow-1 p-3" ref={scrollRef}>
            {messages.filter(m =>
                !m.isTransient ||
                m.role === 'assistant' ||
                m.role === 'notification' ||
                (developerMode && m.role === 'developer') ||
                m.role === "error" ||
                m.role === "diagnostics"
            ).map((msg) => (
                <MessageBubble key={msg.id} msg={msg} onEdit={onEditMessage} onDelete={onDeleteMessage} onRegenerate={onRegenerateMessage} />
            ))}
        </div>
    )
}
