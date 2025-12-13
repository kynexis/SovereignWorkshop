import React, { useState, useEffect } from 'react';
import * as api from '../services/api';

interface CodexManagerModalProps {
    show: boolean;
    onClose: () => void;
    currentSessionId: string | null;
    currentSessionCodexCollectionName?: string | null;
}

interface CollectionDto {
    id: string;
    name: string;
    externalCollectionId?: string | null;
    dimension?: number | null;
}

export const CodexManagerModal: React.FC<CodexManagerModalProps> = ({ show, onClose, currentSessionId }) => {
    const [collections, setCollections] = useState<CollectionDto[]>([]);
    const [isLoading, setIsLoading] = useState(false);
    const [selectedFile, setSelectedFile] = useState<File | null>(null);
    const [newCollectionName, setNewCollectionName] = useState('');
    const [dimension, setDimension] = useState<number>(1024);
    const [linkedCollectionId, setLinkedCollectionId] = useState<string | null>(null);
    const [feedbackMessage, setFeedbackMessage] = useState<string | null>(null);

    const fetchCollections = async () => {
        setIsLoading(true);
        try {
            const cols = await api.listCodexCollections();
            setCollections(cols);
        } catch (error) {
            console.error("Failed to fetch codex collections:", error);
        } finally {
            setIsLoading(false);
        }
    };

    useEffect(() => {
        if (show) {
            fetchCollections();
        }
    }, [show]);

    const handleLink = async (collectionId: string, collectionName?: string) => {
        if (!currentSessionId) {
            alert('No active session to link to.');
            return;
        }
        try {
            // Link by collection id (GUID) on the server; server will keep the authoritative mapping.
            // Send the collection name too so the server can cache a human-friendly display name.
            await api.linkSessionToCollectionById(currentSessionId, collectionId, collectionName);
            // Provide minimal inline UI feedback instead of just closing immediately.
            setLinkedCollectionId(collectionId);
            setFeedbackMessage(`Session linked to ${collectionName ?? collectionId}`);
            // Optionally auto-close after short delay
            setTimeout(() => {
                setFeedbackMessage(null);
                onClose();
            }, 1200);
        } catch (error) {
            console.error("Failed to link collection:", error);
            setFeedbackMessage('Failed to link collection.');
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
            // Use Librarian admin/seed endpoint for uploads.
            // This delegates embedding/intake to the Librarian service.
            await api.uploadToLibrarianSeed(selectedFile, newCollectionName, dimension);
            alert(`File uploaded to new collection '${newCollectionName}'`);
            setNewCollectionName('');
            setSelectedFile(null);
            await fetchCollections(); // Refresh the list
        } catch (error) {
            console.error("Failed to upload codex:", error);
            alert('Failed to upload codex.');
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
                <h2>Manage Codex</h2>
                <p>Link a reusable Codex collection to this session.</p>

                <div className="collection-list">
                    <h4>Available Collections</h4>
                    {isLoading ? <p>Loading...</p> : (
                        <ul>
                            {collections.map(c => (
                                <li key={c.id} style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
                                    <div>
                                        <strong>{c.name}</strong>
                                        {c.dimension ? <span style={{ marginLeft: 8, color: '#666' }}>dim:{c.dimension}</span> : null}
                                    </div>
                                    <button
                                        onClick={() => handleLink(c.id, c.name)}
                                        disabled={!currentSessionId || linkedCollectionId === c.id}
                                    >
                                        {linkedCollectionId === c.id ? 'Linked' : 'Link'}
                                    </button>
                                </li>
                            ))}
                        </ul>
                    )}
                </div>

                <hr />

                <div className="upload-section">
                    <h4>Upload to New Collection</h4>
                    <div style={{ display: 'flex', flexDirection: 'column', gap: '0.5rem' }}>
                        {feedbackMessage && <div style={{ marginTop: 8, color: '#086', fontWeight: 600 }}>{feedbackMessage}</div>}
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