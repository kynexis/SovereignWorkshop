import React, { useRef, useState, useEffect } from 'react';
import { useUIStore } from '../store/uiStore';

type Props = {
    sidebar: React.ReactNode;
    main: React.ReactNode;
    overlay?: React.ReactNode;
};

export const ThreeColumnLayout: React.FC<Props> = ({ sidebar, main, overlay }) => {
    const collapsed = useUIStore((s) => s.sidebarCollapsed);
    const sidebarWidth = useUIStore((s) => s.sidebarWidth);
    const setSidebarWidth = useUIStore((s) => s.setSidebarWidth);

    const [width, setWidth] = useState(sidebarWidth);
    const sidebarRef = useRef<HTMLDivElement | null>(null);
    const isDraggingRef = useRef(false);
    const startXRef = useRef(0);
    const startWidthRef = useRef(0);

    // Sync width from store when toggling collapse
    useEffect(() => {
        const w = collapsed ? 0 : sidebarWidth;
        setWidth(w);
        if (sidebarRef.current) {
            sidebarRef.current.style.width = `${w}px`;
        }
    }, [collapsed, sidebarWidth]);

    // Drag handlers — run once, mutate DOM directly during drag
    useEffect(() => {
        const onMouseMove = (e: MouseEvent) => {
            if (!isDraggingRef.current) return;
            const deltaX = e.clientX - startXRef.current;
            const newWidth = Math.max(200, startWidthRef.current + deltaX);
            if (sidebarRef.current) {
                sidebarRef.current.style.width = `${newWidth}px`;
            }
        };

        const onMouseUp = () => {
            if (!isDraggingRef.current) return;
            isDraggingRef.current = false;
            if (sidebarRef.current) {
                sidebarRef.current.style.transition = '';
            }
            document.body.style.cursor = '';
            document.body.style.userSelect = '';
            const finalWidth = sidebarRef.current ? parseInt(sidebarRef.current.style.width, 10) : startWidthRef.current;
            setWidth(finalWidth);
            setSidebarWidth(finalWidth);
        };

        const onTouchMove = (e: TouchEvent) => {
            if (!isDraggingRef.current) return;
            const touch = e.touches[0];
            const deltaX = touch.clientX - startXRef.current;
            const newWidth = Math.max(200, startWidthRef.current + deltaX);
            if (sidebarRef.current) {
                sidebarRef.current.style.width = `${newWidth}px`;
            }
        };

        const onTouchEnd = () => {
            if (!isDraggingRef.current) return;
            isDraggingRef.current = false;
            if (sidebarRef.current) {
                sidebarRef.current.style.transition = '';
            }
            document.body.style.cursor = '';
            document.body.style.userSelect = '';
            const finalWidth = sidebarRef.current ? parseInt(sidebarRef.current.style.width, 10) : startWidthRef.current;
            setWidth(finalWidth);
            setSidebarWidth(finalWidth);
        };

        window.addEventListener('mousemove', onMouseMove);
        window.addEventListener('mouseup', onMouseUp);
        window.addEventListener('touchmove', onTouchMove);
        window.addEventListener('touchend', onTouchEnd);

        return () => {
            window.removeEventListener('mousemove', onMouseMove);
            window.removeEventListener('mouseup', onMouseUp);
            window.removeEventListener('touchmove', onTouchMove);
            window.removeEventListener('touchend', onTouchEnd);
        };
    }, [setSidebarWidth]);

    const onSplitterMouseDown = (e: React.MouseEvent) => {
        if (collapsed) return;
        isDraggingRef.current = true;
        startXRef.current = e.clientX;
        startWidthRef.current = width;
        if (sidebarRef.current) sidebarRef.current.style.transition = 'none';
        document.body.style.cursor = 'col-resize';
        document.body.style.userSelect = 'none';
    };

    const onSplitterTouchStart = (e: React.TouchEvent) => {
        if (collapsed) return;
        const touch = e.touches[0];
        isDraggingRef.current = true;
        startXRef.current = touch.clientX;
        startWidthRef.current = width;
        if (sidebarRef.current) sidebarRef.current.style.transition = 'none';
        document.body.style.cursor = 'col-resize';
        document.body.style.userSelect = 'none';
    };

    return (
        <div className="shell-root">
            <div ref={sidebarRef} className="sidebar-col" style={{ width: collapsed ? 0 : width }}>
                {sidebar}
            </div>
            {!collapsed && (
                <div
                    className="splitter"
                    onMouseDown={onSplitterMouseDown}
                    onTouchStart={onSplitterTouchStart}
                    role="separator"
                    aria-orientation="vertical"
                    aria-valuenow={width}
                    style={{ cursor: 'col-resize', width: 4 }}
                />
            )}
            <div className="main-col">
                <div style={{ flexGrow: 1, display: 'flex', flexDirection: 'column', overflow: 'auto' }}>
                    {main}
                </div>
                {overlay}
            </div>
        </div>
    );
};
