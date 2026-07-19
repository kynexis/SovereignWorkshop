import React, { useEffect, useRef } from 'react'
import { Terminal } from '@xterm/xterm'
import { FitAddon } from '@xterm/addon-fit'
import { WebglAddon } from '@xterm/addon-webgl'
import '@xterm/xterm/css/xterm.css'
import {
    startTerminalHub,
    stopTerminalHub,
    terminalSendData,
    terminalResize
} from '../../services/terminalHub'
import { useTerminalStore } from '../../store/terminalStore'

const TERMINAL_THEME = {
    background: '#0b0f13',
    foreground: '#e6eef8',
    cursor: '#4cc0ff',
    cursorAccent: '#0b0f13',
    selectionBackground: 'rgba(76, 192, 255, 0.3)',
    selectionForeground: '#e6eef8',
    black: '#1a1e24',
    red: '#ef4444',
    green: '#22c55e',
    yellow: '#eab308',
    blue: '#3b82f6',
    magenta: '#a855f7',
    cyan: '#4cc0ff',
    white: '#e6eef8',
    brightBlack: '#4a4e54',
    brightRed: '#f87171',
    brightGreen: '#4ade80',
    brightYellow: '#facc15',
    brightBlue: '#60a5fa',
    brightMagenta: '#c084fc',
    brightCyan: '#7dd3fc',
    brightWhite: '#ffffff',
}

// Encode a string as base64 (UTF-8)
function encodeBase64(text: string): string {
    const bytes = new TextEncoder().encode(text)
    let binary = ''
    for (const byte of bytes) {
        binary += String.fromCharCode(byte)
    }
    return btoa(binary)
}

// Decode base64 to Uint8Array
function decodeBase64(base64: string): Uint8Array {
    const binary = atob(base64)
    const bytes = new Uint8Array(binary.length)
    for (let i = 0; i < binary.length; i++) {
        bytes[i] = binary.charCodeAt(i)
    }
    return bytes
}

export const XtermTerminal: React.FC = () => {
    const containerRef = useRef<HTMLDivElement | null>(null)
    const termRef = useRef<Terminal | null>(null)
    const fitAddonRef = useRef<FitAddon | null>(null)

    const setNotification = useTerminalStore((state: any) => state.setNotification)

    useEffect(() => {
        void startTerminalHub(
            (base64: string) => {
                const bytes = decodeBase64(base64)
                termRef.current?.write(bytes)
            },
            (message: string) => {
                setNotification(message)
                setTimeout(() => setNotification(null), 5000)
            }
        )

        return () => {
            void stopTerminalHub()
        }
    }, [setNotification])

    useEffect(() => {
        const term = new Terminal({
            theme: TERMINAL_THEME,
            fontFamily: '"JetBrains Mono", "Fira Code", "Cascadia Code", "SF Mono", Consolas, "Courier New", monospace',
            fontSize: 13,
            lineHeight: 1.3,
            cursorBlink: true,
            cursorStyle: 'bar',
            allowProposedApi: true,
            scrollback: 5000,
            convertEol: true,
        })

        const fitAddon = new FitAddon()
        term.loadAddon(fitAddon)
        termRef.current = term
        fitAddonRef.current = fitAddon

        try {
            const webgl = new WebglAddon()
            term.loadAddon(webgl)
        } catch {
            console.info('[XtermTerminal] WebGL not available, falling back to canvas renderer')
        }

        if (containerRef.current) {
            term.open(containerRef.current)
            fitAddon.fit()
        }

        // Raw PTY passthrough: send all keystrokes to the server
        term.onData((data) => {
            const base64 = encodeBase64(data)
            void terminalSendData(base64)
        })

        // Handle resize events
        const resizeObserver = new ResizeObserver(() => {
            fitAddon.fit()
            if (termRef.current) {
                terminalResize(termRef.current.cols, termRef.current.rows)
            }
        })
        if (containerRef.current) {
            resizeObserver.observe(containerRef.current)
        }

        return () => {
            resizeObserver.disconnect()
            term.dispose()
            termRef.current = null
            fitAddonRef.current = null
        }
    }, [])

    return (
        <div
            ref={containerRef}
            className="terminal-container"
            style={{ width: '100%', height: '100%', background: '#0b0f13' }}
        />
    )
}
