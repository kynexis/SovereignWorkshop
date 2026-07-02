import React from 'react';
import { useEditorStore } from '../store/editorStore';
import { TabBar } from './TabBar';
import { MonacoEditor } from './MonacoEditor';

const EditorLayout: React.FC = () => {
    const openTabs = useEditorStore(state => state.openTabs);
    const hasTabs = Object.keys(openTabs).length > 0;

    return (
        <div style={{ height: '100%', width: '100%', display: 'flex', flexDirection: 'column' }}>
            {hasTabs && <TabBar />}
            <div style={{ flex: 1, minHeight: 0 }}>
                <MonacoEditor />
            </div>
        </div>
    );
};

export { EditorLayout };
