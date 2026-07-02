import React, { useCallback } from 'react';
import { X } from 'lucide-react';
import { useEditorStore } from '../store/editorStore';

const TabBar: React.FC = () => {
    const openTabs = useEditorStore(state => state.openTabs);
    const activeTabPath = useEditorStore(state => state.activeTabPath);
    const activateTab = useEditorStore(state => state.activateTab);
    const closeTab = useEditorStore(state => state.closeTab);

    const tabEntries = Object.values(openTabs);

    if (tabEntries.length === 0) {
        return null;
    }

    return (
        <div style={{
            display: 'flex',
            backgroundColor: '#252526',
            borderBottom: '1px solid #1e1e1e',
            overflowX: 'auto',
            overflowY: 'hidden',
            minHeight: 36,
            flexShrink: 0,
        }}>
            {tabEntries.map(tab => {
                const isActive = tab.path === activeTabPath;
                return (
                    <TabItem
                        key={tab.path}
                        tab={tab}
                        isActive={isActive}
                        onActivate={() => activateTab(tab.path)}
                        onClose={() => closeTab(tab.path)}
                    />
                );
            })}
        </div>
    );
};

interface TabItemProps {
    tab: { path: string; isDirty: boolean };
    isActive: boolean;
    onActivate: () => void;
    onClose: () => void;
}

const TabItem: React.FC<TabItemProps> = ({ tab, isActive, onActivate, onClose }) => {
    const displayName = useCallback(() => {
        const parts = tab.path.split('/');
        return parts[parts.length - 1] || tab.path;
    }, [tab.path]);

    return (
        <div
            onClick={onActivate}
            style={{
                display: 'flex',
                alignItems: 'center',
                gap: 6,
                padding: '0 12px',
                height: 35,
                minWidth: 0,
                maxWidth: 200,
                cursor: 'pointer',
                fontSize: 13,
                fontFamily: "'Segoe UI', system-ui, sans-serif",
                color: isActive ? '#e0e0e0' : '#969696',
                backgroundColor: isActive ? '#1e1e1e' : 'transparent',
                borderTop: isActive ? '1px solid #007acc' : '1px solid transparent',
                borderRight: '1px solid #2d2d2d',
                userSelect: 'none',
                whiteSpace: 'nowrap',
                overflow: 'hidden',
                textOverflow: 'ellipsis',
            }}
            onMouseEnter={e => {
                if (!isActive) {
                    (e.currentTarget as HTMLDivElement).style.backgroundColor = '#2a2d2e';
                }
            }}
            onMouseLeave={e => {
                if (!isActive) {
                    (e.currentTarget as HTMLDivElement).style.backgroundColor = 'transparent';
                }
            }}
        >
            <span style={{
                overflow: 'hidden',
                textOverflow: 'ellipsis',
                flex: 1,
            }}>
                {displayName()}
            </span>
            {tab.isDirty && (
                <span style={{
                    width: 8,
                    height: 8,
                    borderRadius: '50%',
                    backgroundColor: '#e0e0e0',
                    flexShrink: 0,
                }} />
            )}
            <button
                onClick={(e) => {
                    e.stopPropagation();
                    onClose();
                }}
                style={{
                    display: 'flex',
                    alignItems: 'center',
                    justifyContent: 'center',
                    width: 18,
                    height: 18,
                    padding: 0,
                    border: 'none',
                    borderRadius: 3,
                    backgroundColor: 'transparent',
                    color: isActive ? '#e0e0e0' : '#969696',
                    cursor: 'pointer',
                    flexShrink: 0,
                    fontSize: 14,
                    lineHeight: 1,
                }}
                onMouseEnter={e => {
                    (e.currentTarget as HTMLButtonElement).style.backgroundColor = '#444';
                }}
                onMouseLeave={e => {
                    (e.currentTarget as HTMLButtonElement).style.backgroundColor = 'transparent';
                }}
            >
                <X size={13} />
            </button>
        </div>
    );
};

export { TabBar };
