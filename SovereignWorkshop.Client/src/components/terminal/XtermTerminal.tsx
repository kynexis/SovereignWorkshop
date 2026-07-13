import React, { useEffect, useRef } from 'react'
import { Terminal } from '@xterm/xterm'
import { FitAddon } from '@xterm/addon-fit'
import { WebglAddon } from '@xterm/addon-webgl'
import '@xterm/xterm/css/xterm.css'
import {
    terminalSendInput,
    terminalRequestCompletion,
    startTerminalHub,
    stopTerminalHub,
    terminalJoinSession,
    getTerminalHub
} from '../../services/terminalHub'
import { useTerminalStore } from '../../store/terminalStore'
import { useChatStore } from '../../store/chatStore'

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

const STRIP_ANSI = /\x1b\[[0-9;]*[a-zA-Z]/g

export const XtermTerminal: React.FC = () => {
    const containerRef = useRef<HTMLDivElement | null>(null)
    const termRef = useRef<Terminal | null>(null)
    const fitAddonRef = useRef<FitAddon | null>(null)
    const inputBufferRef = useRef('')
    const cursorPosRef = useRef(0)
    const promptRef = useRef('$ ')
    const historyRef = useRef<string[]>([])
    const historyIndexRef = useRef(-1)
    const redrawLineRef = useRef<((term: Terminal) => void) | null>(null)
    const handledRef = useRef(false)
    const lastJoinedSessionRef = useRef<string | null>(null)

    // Track previous states for coordinate translation during redraws/resizes
    const prevCursorPosRef = useRef(0)
    const prevBufferLenRef = useRef(0)
    const prevColsRef = useRef(80)

    const setNotification = useTerminalStore((state: any) => state.setNotification)

    // First useEffect: Manage the lifecycle of the hub connection
    useEffect(() => {
        void startTerminalHub(
            (text: string) => {
                termRef.current?.write(text)
            },
            (suggestions: string[]) => {
                if (suggestions.length > 0 && termRef.current && redrawLineRef.current) {
                    const completion = suggestions[0]
                    if (completion && completion.startsWith(inputBufferRef.current)) {
                        inputBufferRef.current = completion
                        cursorPosRef.current = completion.length
                        redrawLineRef.current(termRef.current)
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
        ).then(() => {
            // Hub connected — join current session if one exists
            const sessionId = useChatStore.getState().currentSessionId
            if (sessionId) {
                lastJoinedSessionRef.current = sessionId
                void terminalJoinSession(sessionId)
            }
        })

        // Re-join session after auto-reconnect
        const conn = getTerminalHub()
        conn.onreconnected(() => {
            const sessionId = useChatStore.getState().currentSessionId
            if (sessionId) {
                lastJoinedSessionRef.current = sessionId
                void terminalJoinSession(sessionId)
            }
        })

        return () => {
            void stopTerminalHub()
        }
    }, [setNotification])

    // Third useEffect: Rejoin when session changes
    const currentSessionId = useChatStore(state => state.currentSessionId)
    useEffect(() => {
        if (!currentSessionId || currentSessionId === lastJoinedSessionRef.current) return
        lastJoinedSessionRef.current = currentSessionId
        void terminalJoinSession(currentSessionId).catch(() => {})
    }, [currentSessionId])

    // Second useEffect: Manage the local xterm.js instance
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
            prevColsRef.current = term.cols || 80
        }

        // Redraw the current input line: prompt + buffer with cursor at correct position
        const redrawLine = (t: Terminal) => {
            const prompt = promptRef.current
            const buf = inputBufferRef.current
            const pos = cursorPosRef.current

            const promptLen = (prompt.replace(STRIP_ANSI, '') || '').length
            const currentCols = t.cols || 80
            const oldCols = prevColsRef.current || currentCols

            // Helper to get actual terminal cursor coordinates for a given character offset
            const getTerminalCoords = (offset: number, cols: number) => {
                if (offset > 0 && offset % cols === 0) {
                    return {
                        row: Math.floor(offset / cols) - 1,
                        col: cols
                    }
                }
                return {
                    row: Math.floor(offset / cols),
                    col: (offset % cols) + 1
                }
            }

            // 1. Calculate where the cursor physically is using the OLD columns.
            // Since xterm.js doesn't reflow the cursor line on resize, its shape
            // matches the columns used in the previous render.
            const oldOffset = promptLen + prevCursorPosRef.current
            const oldCoords = getTerminalCoords(oldOffset, oldCols)

            // 2. Move cursor up to the first line of the prompt and to the first column
            let clearSeq = ''
            if (oldCoords.row > 0) {
                clearSeq += `\x1b[${oldCoords.row}A` // Move up 'oldCoords.row' lines
            }
            clearSeq += '\r\x1b[J' // Move to column 1, and clear to end of screen

            // 3. Write the clear sequence, prompt, and current buffer
            t.write(clearSeq + prompt + buf)

            // 4. Position the cursor at the target position using the NEW columns
            const newTotalLen = promptLen + buf.length
            const newTargetOffset = promptLen + pos

            const endCoords = getTerminalCoords(newTotalLen, currentCols)
            const targetCoords = getTerminalCoords(newTargetOffset, currentCols)

            const rowsToMoveUp = endCoords.row - targetCoords.row
            let cursorSeq = ''
            if (rowsToMoveUp > 0) {
                cursorSeq += `\x1b[${rowsToMoveUp}A`
            }
            cursorSeq += `\x1b[${targetCoords.col}G`

            t.write(cursorSeq)

            // 5. Save the current state for the next redraw
            prevCursorPosRef.current = pos
            prevBufferLenRef.current = buf.length
            prevColsRef.current = currentCols
        }
        redrawLineRef.current = redrawLine

        // Intercept keys, navigation, and editing combinations via DOM event properties
        term.onKey(({ domEvent: e }) => {
            const ctrl = e.ctrlKey || e.metaKey

            // Backspace handling (Standard and Ctrl)
            if (e.key === 'Backspace') {
                e.preventDefault()
                handledRef.current = true

                const buf = inputBufferRef.current
                const pos = cursorPosRef.current
                if (pos > 0) {
                    if (ctrl) {
                        // Ctrl + Backspace: Delete previous word
                        let wd = pos
                        while (wd > 0 && buf[wd - 1] === ' ') wd--
                        while (wd > 0 && buf[wd - 1] !== ' ') wd--
                        inputBufferRef.current = buf.slice(0, wd) + buf.slice(pos)
                        cursorPosRef.current = wd
                    } else {
                        // Standard Backspace: Delete previous character
                        inputBufferRef.current = buf.slice(0, pos - 1) + buf.slice(pos)
                        cursorPosRef.current = pos - 1
                    }
                    if (termRef.current) redrawLine(termRef.current)
                }
                return
            }

            if (e.key === 'ArrowLeft') {
                e.preventDefault()
                handledRef.current = true
                if (cursorPosRef.current > 0) {
                    cursorPosRef.current--
                    if (termRef.current) redrawLine(termRef.current)
                }
                return
            }

            if (e.key === 'ArrowRight') {
                e.preventDefault()
                handledRef.current = true
                if (cursorPosRef.current < inputBufferRef.current.length) {
                    cursorPosRef.current++
                    if (termRef.current) redrawLine(termRef.current)
                }
                return
            }

            if (e.key === 'ArrowUp') {
                e.preventDefault()
                handledRef.current = true
                const hist = historyRef.current
                if (hist.length > 0) {
                    const idx = Math.min(historyIndexRef.current + 1, hist.length - 1)
                    historyIndexRef.current = idx
                    inputBufferRef.current = hist[hist.length - 1 - idx]
                    cursorPosRef.current = inputBufferRef.current.length
                    if (termRef.current) redrawLine(termRef.current)
                }
                return
            }

            if (e.key === 'ArrowDown') {
                e.preventDefault()
                handledRef.current = true
                if (historyIndexRef.current > 0) {
                    historyIndexRef.current--
                    inputBufferRef.current = historyRef.current[historyRef.current.length - 1 - historyIndexRef.current]
                    cursorPosRef.current = inputBufferRef.current.length
                } else {
                    historyIndexRef.current = -1
                    inputBufferRef.current = ''
                    cursorPosRef.current = 0
                }
                if (termRef.current) redrawLine(termRef.current)
                return
            }

            if (e.key === 'Home') {
                e.preventDefault()
                handledRef.current = true
                if (cursorPosRef.current > 0) {
                    cursorPosRef.current = 0
                    if (termRef.current) redrawLine(termRef.current)
                }
                return
            }

            if (e.key === 'End') {
                e.preventDefault()
                handledRef.current = true
                const len = inputBufferRef.current.length
                if (cursorPosRef.current < len) {
                    cursorPosRef.current = len
                    if (termRef.current) redrawLine(termRef.current)
                }
                return
            }

            if (e.key === 'Enter') {
                e.preventDefault()
                // Do not set handledRef.current = true here so that onData handles the execution
                return
            }

            // Ctrl + C handling
            if ((e.key === 'c' || e.key === 'C') && ctrl) {
                const t = termRef.current
                if (!t) return
                e.preventDefault()
                handledRef.current = true
                t.write('\r\n^C\r\n' + promptRef.current)
                inputBufferRef.current = ''
                cursorPosRef.current = 0
                historyIndexRef.current = -1
                // Reset tracking state
                prevCursorPosRef.current = 0
                prevBufferLenRef.current = 0
                return
            }

            // Ctrl + A handling
            if ((e.key === 'a' || e.key === 'A') && ctrl) {
                e.preventDefault()
                handledRef.current = true
                if (cursorPosRef.current > 0) {
                    cursorPosRef.current = 0
                    if (termRef.current) redrawLine(termRef.current)
                }
                return
            }

            // Ctrl + E handling
            if ((e.key === 'e' || e.key === 'E') && ctrl) {
                e.preventDefault()
                handledRef.current = true
                const len = inputBufferRef.current.length
                if (cursorPosRef.current < len) {
                    cursorPosRef.current = len
                    if (termRef.current) redrawLine(termRef.current)
                }
                return
            }
        })

        term.onData((data) => {
            if (handledRef.current) {
                handledRef.current = false
                return
            }

            switch (data) {
                case '\r': {
                    const t = termRef.current
                    if (!t) return
                    t.write('\r\n')
                    const trimmed = inputBufferRef.current.trim()
                    if (trimmed.length > 0) {
                        historyRef.current.push(inputBufferRef.current)
                        void terminalSendInput(trimmed)
                    }
                    inputBufferRef.current = ''
                    cursorPosRef.current = 0
                    historyIndexRef.current = -1
                    // Reset tracking state
                    prevCursorPosRef.current = 0
                    prevBufferLenRef.current = 0
                    break
                }

                case '\u0009': {
                    if (inputBufferRef.current.length > 0) {
                        void terminalRequestCompletion(inputBufferRef.current)
                    }
                    break
                }

                case '\u007F':
                case '\b': {
                    const buf = inputBufferRef.current
                    if (buf.length > 0 && cursorPosRef.current > 0) {
                        cursorPosRef.current--
                        inputBufferRef.current = buf.slice(0, cursorPosRef.current) + buf.slice(cursorPosRef.current + 1)
                        if (termRef.current) redrawLine(termRef.current)
                    }
                    break
                }

                default:
                    if (data.startsWith('\u001b')) break
                    // Avoid appending unhandled control codes to the textual inputBuffer
                    if (data.charCodeAt(0) < 32 && data !== '\n' && data !== '\r' && data !== '\t') {
                        break
                    }
                    inputBufferRef.current =
                        inputBufferRef.current.slice(0, cursorPosRef.current) +
                        data +
                        inputBufferRef.current.slice(cursorPosRef.current)
                    cursorPosRef.current += data.length
                    if (termRef.current) redrawLine(termRef.current)
                    break
            }
        })

        const resizeObserver = new ResizeObserver(() => {
            fitAddon.fit()
            // Force redraw immediately when width or height changes
            if (termRef.current) {
                redrawLineRef.current?.(termRef.current)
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
            redrawLineRef.current = null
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