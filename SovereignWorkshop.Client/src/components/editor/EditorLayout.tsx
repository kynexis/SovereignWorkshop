import React from 'react';
import { useEditorStore } from '../../store/editorStore';
import { TabBar } from './TabBar';
import { MonacoEditor } from './MonacoEditor';
import { MonacoDiffEditor } from './MonacoDiffEditor';
import { ConflictDiffEditor } from './ConflictDiffEditor';

const EditorLayout: React.FC = () => {
    const openTabs = useEditorStore(state => state.openTabs);
    const diffPath = useEditorStore(state => state.diffPath);
    const conflictPath = useEditorStore(state => state.conflictPath);
    const hasTabs = Object.keys(openTabs).length > 0;

    return (
        <div style={{ height: '100%', width: '100%', display: 'flex', flexDirection: 'column' }}>
            {hasTabs && !conflictPath && <TabBar />}
            {conflictPath && <TabBar />}
            <div style={{ flex: 1, minHeight: 0, position: 'relative' }}>
                {conflictPath ? <ConflictDiffEditor /> : diffPath ? <MonacoDiffEditor /> : <MonacoEditor />}
            </div>
        </div>
    );
};

export { EditorLayout };
