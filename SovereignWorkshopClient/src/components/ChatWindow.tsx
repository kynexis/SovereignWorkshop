import React, { useEffect, useRef } from 'react'
import { useChatStore } from '../store/chatStore'
import { MessageBubble } from './MessageBubble'

export function ChatWindow() {
  const { messages } = useChatStore()
  const listRef = useRef<HTMLDivElement>(null)

  useEffect(() => {
    listRef.current?.lastElementChild?.scrollIntoView({ behavior: 'smooth' })
  }, [messages])

  return (
    <div ref={listRef} className="flex-1 overflow-y-auto p-3">
      {messages.map((m) => (
        <MessageBubble key={m.id} msg={m} />
      ))}
    </div>
  )
}
