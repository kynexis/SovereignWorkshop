import React from 'react'
import { COMMANDS } from '../../services/commands'

interface HelpModalProps {
    show: boolean
    onClose: () => void
}

export const HelpModal: React.FC<HelpModalProps> = ({ show, onClose }) => {
    if (!show) return null

    const handleBackdropClick = (e: React.MouseEvent) => {
        if (e.target === e.currentTarget) onClose()
    }

    const sorted = [...COMMANDS].sort((a, b) => a.name.localeCompare(b.name))

    return (
        <div className="modal-backdrop" onClick={handleBackdropClick}>
            <div className="modal-content" style={{ maxWidth: 520, width: '90%' }}>
                <div className="task-modal-header">
                    <h3>Available Commands</h3>
                    <button className="task-modal-close" onClick={onClose}>&times;</button>
                </div>

                <div className="task-modal-body" style={{ maxHeight: 400, overflowY: 'auto' }}>
                    <table style={{ width: '100%', borderCollapse: 'collapse', fontSize: 13 }}>
                        <thead>
                            <tr style={{ borderBottom: '1px solid rgba(255,255,255,0.1)' }}>
                                <th style={{ textAlign: 'left', padding: '8px 4px', color: '#f0c040', fontFamily: 'monospace' }}>Command</th>
                                <th style={{ textAlign: 'left', padding: '8px 4px', color: '#999' }}>Description</th>
                            </tr>
                        </thead>
                        <tbody>
                            {sorted.map(cmd => (
                                <tr key={cmd.name} style={{ borderBottom: '1px solid rgba(255,255,255,0.03)' }}>
                                    <td style={{ padding: '6px 4px', fontFamily: 'monospace', color: '#e6eef8', whiteSpace: 'nowrap' }}>
                                        {cmd.name}
                                    </td>
                                    <td style={{ padding: '6px 4px', color: '#888' }}>
                                        {cmd.description}
                                    </td>
                                </tr>
                            ))}
                        </tbody>
                    </table>
                </div>

                <div className="task-modal-footer" style={{ justifyContent: 'flex-end' }}>
                    <button
                        onClick={onClose}
                        style={{
                            backgroundColor: '#f0c040',
                            color: '#1a1a2e',
                            border: 'none',
                            padding: '6px 16px',
                            borderRadius: 4,
                            cursor: 'pointer',
                            fontWeight: 'bold'
                        }}
                    >
                        Close
                    </button>
                </div>
            </div>
        </div>
    )
}
