import React, { useEffect, useRef } from 'react'
import { Terminal } from '@xterm/xterm'
import { FitAddon } from '@xterm/addon-fit'
import { WebglAddon } from '@xterm/addon-webgl'
import '@xterm/xterm/css/xterm.css'
import { terminalSendInput, terminalRequestCompletion, startTerminalHub, stopTerminalHub } from '../services/terminalHub'
import { useTerminalStore } from '../store/terminalStore'
import { useChatStore } from '../store/chatStore'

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

export const XtermTerminal: React.FC = () => {
    const containerRef = useRef<HTMLDivElement | null>(null)
    const termRef = useRef<Terminal | null>(null)
    const fitAddonRef = useRef<FitAddon | null>(null)
    const hubInitialized = useRef(false)
    const inputBufferRef = useRef('')
    const promptRef = useRef('$ ')

    const setNotification = useTerminalStore((state: any) => state.setNotification)

    useEffect(() => {
        if (hubInitialized.current) return
        hubInitialized.current = true

        void startTerminalHub(
            (text: string) => {
                termRef.current?.write(text)
            },
            (suggestions: string[]) => {
                if (suggestions.length > 0 && termRef.current) {
                    const term = termRef.current
                    const currentBuffer = inputBufferRef.current
                    const completion = suggestions[0]

                    if (completion && completion.startsWith(currentBuffer)) {
                        const remainder = completion.slice(currentBuffer.length)
                        inputBufferRef.current = completion
                        term.write(remainder)
                    }
                }
            },
            (prompt: string) => {
                promptRef.current = prompt
            },
            (message: string) => {
                setNotification(message)
                setTimeout(() => setNotification(null), 5000)
            }
        )

        return () => {
            stopTerminalHub()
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

        const currentSessionId = useChatStore.getState().currentSessionId
        if (currentSessionId) {
            void import('../services/terminalHub').then(({ terminalJoinSession }) =>
                terminalJoinSession(currentSessionId)
            )
        }

        term.onData((data) => {
            const term = termRef.current
            if (!term) return

            switch (data) {
                case '\r':
                    term.write('\r\n')
                    const buffered = inputBufferRef.current.trim()
                    if (buffered.length > 0) {
                        // Send the command to the server; wait for the server to output results and prompt
                        void terminalSendInput(buffered)
                        inputBufferRef.current = ''
                    } else {
                        // If the user pressed enter on an empty line, just print a fresh prompt locally
                        term.write(promptRef.current)
                    }
                    break

                case '\u0003': // Ctrl+C
                    term.write('\r\n^C\r\n' + promptRef.current)
                    inputBufferRef.current = ''
                    break

                case '\u007F': { // Backspace
                    const buf = inputBufferRef.current
                    if (buf.length > 0) {
                        inputBufferRef.current = buf.slice(0, -1)
                        term.write('\b \b')
                    }
                    break
                }

                case '\u0009': { // Tab
                    const buf = inputBufferRef.current
                    if (buf.length > 0) {
                        void terminalRequestCompletion(buf)
                    }
                    break
                }

                default:
                    inputBufferRef.current += data
                    term.write(data)
                    break
            }
        })

        const resizeObserver = new ResizeObserver(() => {
            fitAddon.fit()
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
    // eslint-disable-next-line react-hooks/exhaustive-deps
    return (
        <div
            ref={containerRef}
            className="terminal-container"
            style={{ width: '100%', height: '100%', background: '#0b0f13' }}
        />
    )
}
