import React from 'react';
import { useChatStore } from '../../store/chatStore';

export function ChatHeader() {
    const { sessionName, isSending } = useChatStore(state => ({
        sessionName: state.sessionName,
        isSending: state.isSending,
    }));

    return (
        <div className="flex items-center justify-between p-4 bg-gray-800 text-white shadow-md border-b border-gray-700" style={{ background: 'linear-gradient(180deg,#0e1114 0%,#0b0d10 100%)' }}>
            <h1 className="text-xl font-semibold">Sovereign Workshop</h1>
            <div className="text-lg">
                {sessionName} {isSending && <span className="text-gray-400">(Sending...)</span>}
            </div>
        </div>
    );
}
