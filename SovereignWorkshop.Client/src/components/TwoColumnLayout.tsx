import React, { useRef, useState, useEffect } from 'react'

type Props = {
    left: React.ReactNode
    right: React.ReactNode
    overlay?: React.ReactNode
}

export const TwoColumnLayout: React.FC<Props> = ({ left, right, overlay }) => {
    // Start with a sane default width for the left column (px)
    const [leftWidth, setLeftWidth] = useState<number>(400)
    const rootRef = useRef<HTMLDivElement | null>(null)
    const isDraggingRef = useRef(false)
    const startXRef = useRef(0)
    const startWidthRef = useRef(0)

    useEffect(() => {
        const onMouseMove = (e: MouseEvent) => {
            if (!isDraggingRef.current) return
            const deltaX = e.clientX - startXRef.current
            const newWidth = Math.max(200, startWidthRef.current + deltaX) // enforce min width
            setLeftWidth(newWidth)
        }

        const onMouseUp = () => {
            if (!isDraggingRef.current) return
            isDraggingRef.current = false
            document.body.style.cursor = ''
            document.body.style.userSelect = ''
        }

        // Touch support
        const onTouchMove = (e: TouchEvent) => {
            if (!isDraggingRef.current) return
            const touch = e.touches[0]
            const deltaX = touch.clientX - startXRef.current
            const newWidth = Math.max(200, startWidthRef.current + deltaX)
            setLeftWidth(newWidth)
        }

        const onTouchEnd = () => {
            if (!isDraggingRef.current) return
            isDraggingRef.current = false
            document.body.style.cursor = ''
            document.body.style.userSelect = ''
        }

        window.addEventListener('mousemove', onMouseMove)
        window.addEventListener('mouseup', onMouseUp)
        window.addEventListener('touchmove', onTouchMove)
        window.addEventListener('touchend', onTouchEnd)

        return () => {
            window.removeEventListener('mousemove', onMouseMove)
            window.removeEventListener('mouseup', onMouseUp)
            window.removeEventListener('touchmove', onTouchMove)
            window.removeEventListener('touchend', onTouchEnd)
        }
    }, [])

    const onSplitterMouseDown = (e: React.MouseEvent) => {
        isDraggingRef.current = true
        startXRef.current = e.clientX
        startWidthRef.current = leftWidth
        document.body.style.cursor = 'col-resize'
        document.body.style.userSelect = 'none'
    }

    const onSplitterTouchStart = (e: React.TouchEvent) => {
        const touch = e.touches[0]
        isDraggingRef.current = true
        startXRef.current = touch.clientX
        startWidthRef.current = leftWidth
        document.body.style.cursor = 'col-resize'
        document.body.style.userSelect = 'none'
    }

    return (
        <div ref={rootRef} className="two-col-root" style={{ display: 'flex', height: '100vh', width: '100vw' }}>
            <div className="left-col" style={{ width: leftWidth, minWidth: 300, overflow: 'auto' }}>{left}</div>
            <div
                className="splitter"
                onMouseDown={onSplitterMouseDown}
                onTouchStart={onSplitterTouchStart}
                role="separator"
                aria-orientation="vertical"
                aria-valuenow={leftWidth}
                style={{ cursor: 'col-resize', width: 4, background: '#444' }}
            />
            <div className="right-col" style={{ flexGrow: 1, display: 'flex', flexDirection: 'column', overflow: 'hidden', position: 'relative' }}>
                <div style={{ flexGrow: 1, display: 'flex', flexDirection: 'column', overflow: 'auto' }}>{right}</div>
                {overlay}
            </div>
        </div>
    )
}