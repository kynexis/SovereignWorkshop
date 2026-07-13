import React, { useState, useEffect } from 'react';
import * as api from '../../services/api';
import type { SessionCollectionLinkDto } from '../../types/chat';

interface CollectionManagerModalProps {
    show: boolean;
    onClose: () => void;
    currentSessionId: string | null;
}

interface CollectionDto {
    id: string;
    name: string;
    externalCollectionId?: string | null;
    dimension?: number | null;
}

export const CollectionManagerModal: React.FC<CollectionManagerModalProps> = ({ show, onClose, currentSessionId }) => {
    const [collections, setCollections] = useState<CollectionDto[]>([]);
    const [linkedCollections, setLinkedCollections] = useState<SessionCollectionLinkDto[]>([]);
    const [isLoading, setIsLoading] = useState(false);
    const [selectedFile, setSelectedFile] = useState<File | null>(null);
    const [newCollectionName, setNewCollectionName] = useState('');
    const [dimension, setDimension] = useState<number>(1024);
    const [feedbackMessage, setFeedbackMessage] = useState<string | null>(null);

    const fetchCollections = async () => {
        setIsLoading(true);
        try {
            const cols = await api.listCollections();
            setCollections(cols);
        } catch (error) {
            console.error("Failed to fetch collection:", error);
        } finally {
            setIsLoading(false);
        }
    };

    const fetchLinkedCollections = async () => {
        if (!currentSessionId) return;
        try {
            const links = await api.getLinkedCollections(currentSessionId);
            // Filter out implicit session_* collections — they're auto-managed short-term memory.
            setLinkedCollections(links.filter(l => !l.collectionName.startsWith('session_')));
        } catch (error) {
            console.error("Failed to fetch linked collections:", error);
        }
    };

    useEffect(() => {
        if (show) {
            fetchCollections();
            fetchLinkedCollections();
        }
    }, [show, currentSessionId]);

    const isLinked = (collectionId: string) => {
        return linkedCollections.some(l => l.collectionId === collectionId);
    };

    const getLinkInfo = (collectionId: string) => {
        return linkedCollections.find(l => l.collectionId === collectionId);
    };

    const handleLink = async (collectionId: string, collectionName?: string) => {
        if (!currentSessionId) {
            alert('No active session to link to.');
            return;
        }
        try {
            await api.linkSessionToCollectionById(currentSessionId, collectionId, collectionName);
            setFeedbackMessage(`Linked ${collectionName ?? collectionId}`);
            await fetchLinkedCollections();
            setTimeout(() => setFeedbackMessage(null), 2000);
        } catch (error) {
            console.error("Failed to link collection:", error);
            setFeedbackMessage('Failed to link collection.');
            setTimeout(() => setFeedbackMessage(null), 2500);
        }
    };

    const handleUnlink = async (collectionId: string, collectionName?: string) => {
        if (!currentSessionId) return;
        try {
            await api.unlinkCollection(currentSessionId, collectionId);
            setFeedbackMessage(`Unlinked ${collectionName ?? collectionId}`);
            await fetchLinkedCollections();
            setTimeout(() => setFeedbackMessage(null), 2000);
        } catch (error) {
            console.error("Failed to unlink collection:", error);
            setFeedbackMessage('Failed to unlink collection.');
            setTimeout(() => setFeedbackMessage(null), 2500);
        }
    };

    const handleFileChange = (event: React.ChangeEvent<HTMLInputElement>) => {
        if (event.target.files) {
            setSelectedFile(event.target.files[0]);
        }
    };

    const handleUpload = async () => {
        if (!selectedFile) {
            alert('Please select a file to upload.');
            return;
        }
        if (!newCollectionName) {
            alert('Please provide a name for the new collection.');
            return;
        }

        setIsLoading(true);
        try {
            await api.uploadToLibrarianSeed(selectedFile, newCollectionName, dimension);
            setFeedbackMessage(`Uploaded to new collection '${newCollectionName}'`);
            setNewCollectionName('');
            setSelectedFile(null);
            await fetchCollections();
            setTimeout(() => setFeedbackMessage(null), 2000);
        } catch (error) {
            console.error("Failed to upload collection:", error);
            alert('Failed to upload collection.');
        } finally {
            setIsLoading(false);
        }
    };

    if (!show) {
        return null;
    }

    return (
        <div className="modal-backdrop">
            <div className="modal-content">
                <h2>Manage Collection</h2>
                <p>Link reusable Collection collections to this session.</p>

                {feedbackMessage && (
                    <div style={{ padding: '6px 10px', marginBottom: 8, borderRadius: 4, background: '#e6f9ee', color: '#086', fontWeight: 600, fontSize: 13 }}>
                        {feedbackMessage}
                    </div>
                )}

                <div className="collection-list">
                    <h4>Available Collections</h4>
                    {isLoading ? <p>Loading...</p> : (
                        <ul style={{ listStyle: 'none', padding: 0, margin: 0 }}>
                            {collections.filter(c => !c.name.startsWith('session_')).map(c => {
                                const linked = isLinked(c.id);
                                const linkInfo = getLinkInfo(c.id);
                                return (
                                    <li key={c.id} style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', padding: '6px 0', borderBottom: '1px solid #eee' }}>
                                        <div style={{ display: 'flex', alignItems: 'center', gap: 8 }}>
                                            <strong>{c.name}</strong>
                                            {c.dimension ? <span style={{ color: '#666', fontSize: 12 }}>dim:{c.dimension}</span> : null}
                                            {linked && linkInfo && (
                                                <span title={linkInfo.isWarm ? 'Warm (actively queried)' : 'Cold'} style={{
                                                    display: 'inline-block',
                                                    width: 8,
                                                    height: 8,
                                                    borderRadius: '50%',
                                                    background: linkInfo.isWarm ? '#22c55e' : '#94a3b8'
                                                }} />
                                            )}
                                        </div>
                                        <button
                                            onClick={() => linked
                                                ? handleUnlink(c.id, c.name)
                                                : handleLink(c.id, c.name)
                                            }
                                            disabled={!currentSessionId || isLoading}
                                            style={{
                                                padding: '3px 10px',
                                                borderRadius: 4,
                                                border: 'none',
                                                cursor: currentSessionId ? 'pointer' : 'not-allowed',
                                                background: linked ? '#f87171' : '#3b82f6',
                                                color: 'white',
                                                fontSize: 12,
                                            }}
                                        >
                                            {linked ? 'Unlink' : 'Link'}
                                        </button>
                                    </li>
                                );
                            })}
                        </ul>
                    )}
                </div>

                <hr />

                <div className="upload-section">
                    <h4>Upload to New Collection</h4>
                    <div style={{ display: 'flex', flexDirection: 'column', gap: '0.5rem' }}>
                        <input
                            type="text"
                            placeholder="New collection name..."
                            value={newCollectionName}
                            onChange={(e) => setNewCollectionName(e.target.value)}
                        />
                        <input
                            type="number"
                            min={1}
                            value={dimension}
                            onChange={(e) => setDimension(Number(e.target.value))}
                            placeholder="Embedding dimension (e.g. 1024)"
                        />
                        <input type="file" onChange={handleFileChange} accept=".txt,.md" />
                        <button onClick={handleUpload} disabled={!selectedFile || !newCollectionName || isLoading}>
                            {isLoading ? 'Uploading...' : 'Upload'}
                        </button>
                    </div>
                </div>

                <button onClick={onClose} style={{ marginTop: '1rem' }}>Close</button>
            </div>
        </div>
    );
};
