import React, { useState, useEffect } from 'react';
import * as api from '../services/api';

interface CodexManagerModalProps {
    show: boolean;
    onClose: () => void;
    currentSessionId: string | null;
    currentSessionCodexCollectionName: string | null;
}

export const CodexManagerModal: React.FC<CodexManagerModalProps> = ({ show, onClose, currentSessionId }) => {
    const [collections, setCollections] = useState<string[]>([]);
    const [isLoading, setIsLoading] = useState(false);
    const [selectedFile, setSelectedFile] = useState<File | null>(null);
    const [newCollectionName, setNewCollectionName] = useState('');
    const [dimension, setDimension] = useState<number>(1024);


    const fetchCollections = async () => {
        setIsLoading(true);
        try {
            const collections = await api.listCodexCollections();
            setCollections(collections);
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

    const handleLink = async (collectionName: string) => {
        if (!currentSessionId) {
            alert('No active session to link to.');
            return;
        }
        try {
            await api.linkSessionToCollection(currentSessionId, collectionName);
            alert(`Session linked to ${collectionName}`);
            onClose(); // Close modal on success
        } catch (error) {
            console.error("Failed to link collection:", error);
            alert('Failed to link collection.');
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
            // This delegates embedding/intake to the Librarian service (Phase 3.5 migration).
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
                                <li key={c} style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
                                    <span>{c}</span>
                                    <button onClick={() => handleLink(c)} disabled={!currentSessionId}>Link</button>
                                </li>
                            ))}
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