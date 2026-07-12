import React, { useState, useEffect } from 'react';
import { useChatStore } from '../store/chatStore';
import { useSettingsStore, getAgentConfigByKey } from '../store/settingsStore';
import * as api from '../services/api';

interface SystemInstructionsModalProps {
    show: boolean;
    onClose: () => void;
}

export const SystemInstructionsModal: React.FC<SystemInstructionsModalProps> = ({ show, onClose }) => {
    const currentSessionId = useChatStore(s => s.currentSessionId);
    const { selectedAgentRole, systemInstructions, customInstructions, set } = useSettingsStore();

    const [composedPrompt, setComposedPrompt] = useState('');
    const [customText, setCustomText] = useState('');
    const [saving, setSaving] = useState(false);
    const [loading, setLoading] = useState(false);
    const [error, setError] = useState<string | null>(null);

    // Load current values when modal opens
    useEffect(() => {
        if (!show) return;

        setLoading(true);
        setError(null);

        const agentConfig = getAgentConfigByKey(selectedAgentRole);
        const agentRole = agentConfig?.role ?? 'Assistant';

        // If we have an active session, load from server
        if (currentSessionId) {
            api.getSession(currentSessionId)
                .then(session => {
                    setComposedPrompt(session.systemInstructions ?? '');
                    setCustomText(session.customInstructions ?? '');
                })
                .catch(err => {
                    console.warn('Failed to load session instructions, falling back to compose', err);
                    composeFromStore(agentRole);
                })
                .finally(() => setLoading(false));
        } else {
            // No session: compose from store values for preview
            composeFromStore(agentRole);
        }

        function composeFromStore(role: string) {
            api.composePrompt(role, customInstructions || undefined)
                .then(result => {
                    setComposedPrompt(result.systemInstructions ?? '');
                    setCustomText(customInstructions ?? '');
                })
                .catch(err => {
                    console.warn('Failed to compose preview prompt', err);
                    setComposedPrompt(systemInstructions ?? '');
                    setCustomText(customInstructions ?? '');
                })
                .finally(() => setLoading(false));
        }
    }, [show]);

    // Recompose preview when custom text changes
    const handleCustomChange = (value: string) => {
        setCustomText(value);

        // Debounced re-compose for live preview
        const agentConfig = getAgentConfigByKey(selectedAgentRole);
        const agentRole = agentConfig?.role ?? 'Assistant';

        clearTimeout((window as any)._composeTimeout);
        (window as any)._composeTimeout = setTimeout(() => {
            api.composePrompt(agentRole, value || undefined)
                .then(result => setComposedPrompt(result.systemInstructions ?? ''))
                .catch(() => { /* ignore preview errors */ });
        }, 400);
    };

    const handleSave = async () => {
        setSaving(true);
        setError(null);

        try {
            const trimmed = customText.trim() || null;

            if (currentSessionId) {
                // Persist to session
                const result = await api.updateSessionCustomInstructions(currentSessionId, trimmed);
                set('systemInstructions', result.systemInstructions ?? '');
                set('customInstructions', result.customInstructions ?? '');
            } else {
                // No session: compose and store locally
                const agentConfig = getAgentConfigByKey(selectedAgentRole);
                const agentRole = agentConfig?.role ?? 'Assistant';
                const result = await api.composePrompt(agentRole, trimmed || undefined);
                set('systemInstructions', result.systemInstructions ?? '');
                set('customInstructions', trimmed ?? '');
            }

            onClose();
        } catch (err) {
            console.error('Failed to save custom instructions', err);
            setError('Failed to save. Check console for details.');
        } finally {
            setSaving(false);
        }
    };

    const handleCancel = () => {
        onClose();
    };

    const handleBackdropClick = (e: React.MouseEvent) => {
        if (e.target === e.currentTarget) handleCancel();
    };

    if (!show) return null;

    return (
        <div className="modal-backdrop" onClick={handleBackdropClick}>
            <div className="modal-content" style={{ maxWidth: 700, width: '90%' }}>
                <div className="task-modal-header">
                    <h3>System Instructions</h3>
                    <button className="task-modal-close" onClick={handleCancel}>&times;</button>
                </div>

                <div className="task-modal-body">
                    {loading ? (
                        <div style={{ color: 'gray', fontSize: 13 }}>Loading...</div>
                    ) : (
                        <>
                            <div style={{ marginBottom: 12 }}>
                                <label style={{ fontSize: 13, fontWeight: 'bold', display: 'block', marginBottom: 4 }}>
                                    Composed System Prompt (read-only)
                                </label>
                                <textarea
                                    value={composedPrompt}
                                    readOnly
                                    rows={12}
                                    style={{
                                        width: '100%',
                                        backgroundColor: '#f5f5f5',
                                        color: '#333',
                                        border: '1px solid #ddd',
                                        borderRadius: 4,
                                        padding: 8,
                                        fontSize: 12,
                                        fontFamily: 'monospace',
                                        resize: 'vertical'
                                    }}
                                />
                                <div style={{ fontSize: 11, color: 'gray', marginTop: 4 }}>
                                    This is the full system prompt: agent role prompt + your custom instructions + workspace context (when applicable).
                                </div>
                            </div>

                            <div style={{ marginBottom: 12 }}>
                                <label style={{ fontSize: 13, fontWeight: 'bold', display: 'block', marginBottom: 4 }}>
                                    Your Custom Instructions
                                </label>
                                <textarea
                                    value={customText}
                                    onChange={(e) => handleCustomChange(e.target.value)}
                                    rows={6}
                                    placeholder="Add custom instructions on top of the agent's base prompt..."
                                    style={{
                                        width: '100%',
                                        border: '1px solid #ddd',
                                        borderRadius: 4,
                                        padding: 8,
                                        fontSize: 12,
                                        fontFamily: 'monospace',
                                        resize: 'vertical'
                                    }}
                                />
                                <div style={{ fontSize: 11, color: 'gray', marginTop: 4 }}>
                                    These instructions will be appended after the agent's base prompt. Leave empty for default agent behavior.
                                </div>
                            </div>

                            {!currentSessionId && (
                                <div style={{
                                    fontSize: 11,
                                    color: '#e67e22',
                                    backgroundColor: '#fef9e7',
                                    border: '1px solid #f9e79f',
                                    borderRadius: 4,
                                    padding: '6px 8px',
                                    marginBottom: 8
                                }}>
                                    No active session. Changes will be stored locally and persisted when a session is created.
                                </div>
                            )}

                            {error && (
                                <div style={{
                                    fontSize: 12,
                                    color: '#e74c3c',
                                    backgroundColor: '#fdedec',
                                    border: '1px solid #e74c3c',
                                    borderRadius: 4,
                                    padding: '6px 8px',
                                    marginBottom: 8
                                }}>
                                    {error}
                                </div>
                            )}
                        </>
                    )}
                </div>

                <div className="task-modal-footer">
                    <button onClick={handleCancel} disabled={saving} style={{ marginRight: 8 }}>
                        Cancel
                    </button>
                    <button
                        onClick={handleSave}
                        disabled={saving || loading}
                        style={{
                            backgroundColor: saving || loading ? '#95a5a6' : '#3498db',
                            color: 'white',
                            border: 'none',
                            padding: '6px 16px',
                            borderRadius: 4,
                            cursor: saving || loading ? 'not-allowed' : 'pointer'
                        }}
                    >
                        {saving ? 'Saving...' : 'Save'}
                    </button>
                </div>
            </div>
        </div>
    );
};
