import React, { useEffect, useRef } from 'react'
import { MessageBubble } from './MessageBubble'
import { useSettingsStore } from '../store/settingsStore'
import { UiMessage } from '../types/chat'

interface ChatWindowProps {
    messages: UiMessage[];
}

export const ChatWindow: React.FC<ChatWindowProps> = ({ messages }) => {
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
                (developerMode && m.role === 'developer') ||
                m.role === "error" ||
                m.role === "diagnostics"
            ).map((msg) => (
                <MessageBubble key={msg.id} msg={msg} />
            ))}
        </div>
    )
}
