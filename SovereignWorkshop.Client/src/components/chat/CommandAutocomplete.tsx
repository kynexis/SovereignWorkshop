import React, { useMemo, useEffect } from 'react'
import { useFloating, offset, flip, shift, autoUpdate, FloatingPortal } from '@floating-ui/react'
import { CommandDef, matchCommands } from '../../services/commands'

interface CommandAutocompleteProps {
    anchorRef: { current: HTMLDivElement | null }
    prefix: string
    activeIndex: number
    onSelect: (command: string) => void
    onClose: () => void
}

export const CommandAutocomplete: React.FC<CommandAutocompleteProps> = ({ anchorRef, prefix, activeIndex, onSelect, onClose }) => {
    const matches = useMemo(() => matchCommands(prefix), [prefix])

    const { refs, floatingStyles, isPositioned } = useFloating({
        placement: 'top-start',
        elements: { reference: anchorRef.current },
        middleware: [offset(8), flip(), shift({ padding: 8 })],
        whileElementsMounted: autoUpdate,
    })

    useEffect(() => {
        refs.setReference(anchorRef.current)
    }, [refs.setReference, anchorRef.current])

    if (matches.length === 0) return null

    return (
        <FloatingPortal>
            <div
                ref={refs.setFloating}
                style={{
                    ...floatingStyles,
                    zIndex: 9999,
                    background: '#1a1d23',
                    border: '1px solid rgba(255,255,255,0.1)',
                    borderRadius: 8,
                    padding: '4px 0',
                    minWidth: 280,
                    maxWidth: 400,
                    boxShadow: '0 8px 24px rgba(0,0,0,0.4)',
                    overflow: 'hidden',
                    visibility: isPositioned ? 'visible' : 'hidden',
                }}
            >
                <div style={{ padding: '4px 12px', fontSize: 11, color: '#666', textTransform: 'uppercase', letterSpacing: 1 }}>
                    Commands
                </div>
                {matches.map((cmd, i) => (
                    <CommandItem
                        key={cmd.name}
                        cmd={cmd}
                        isActive={i === activeIndex}
                        onSelect={() => {
                            onSelect(cmd.name)
                            onClose()
                        }}
                    />
                ))}
            </div>
        </FloatingPortal>
    )
}

interface CommandItemProps {
    cmd: CommandDef
    isActive: boolean
    onSelect: () => void
}

const CommandItem: React.FC<CommandItemProps> = ({ cmd, isActive, onSelect }) => {
    const [hovered, setHovered] = React.useState(false)

    const isHighlighted = isActive || hovered

    return (
        <div
            role="option"
            aria-selected={isActive}
            onMouseDown={(e) => {
                e.preventDefault()
                onSelect()
            }}
            onMouseEnter={() => setHovered(true)}
            onMouseLeave={() => setHovered(false)}
            style={{
                padding: '6px 12px',
                cursor: 'pointer',
                background: isHighlighted ? 'rgba(240,192,64,0.12)' : 'transparent',
                display: 'flex',
                justifyContent: 'space-between',
                alignItems: 'baseline',
                gap: 12,
                transition: 'background 0.1s',
            }}
        >
            <span style={{
                fontSize: 13,
                fontWeight: 600,
                color: isHighlighted ? '#f0c040' : '#e6eef8',
                fontFamily: 'monospace',
            }}>
                {cmd.name}
            </span>
            <span style={{
                fontSize: 11,
                color: isHighlighted ? '#b0a080' : '#666',
                textAlign: 'right',
                flex: 1,
            }}>
                {cmd.description}
            </span>
        </div>
    )
}