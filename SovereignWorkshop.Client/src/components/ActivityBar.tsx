import React from 'react';
import { MessageSquare, LayoutDashboard, CheckSquare, Activity, FileCode, ChevronLeft, ChevronRight } from 'lucide-react';
import { useUIStore, ViewName } from '../store/uiStore';

const items: { view: ViewName; icon: React.ElementType; label: string }[] = [
    { view: 'chat', icon: MessageSquare, label: 'Chat' },
    { view: 'tasks', icon: CheckSquare, label: 'Tasks' },
    { view: 'dashboard', icon: LayoutDashboard, label: 'Dashboard' },
    { view: 'diagnostics', icon: Activity, label: 'Diagnostics' },
    { view: 'editor', icon: FileCode, label: 'Editor' },
];

export const ActivityBar: React.FC = () => {
    const activeView = useUIStore((s) => s.activeView);
    const setActiveView = useUIStore((s) => s.setActiveView);
    const sidebarCollapsed = useUIStore((s) => s.sidebarCollapsed);
    const toggleSidebar = useUIStore((s) => s.toggleSidebar);

    return (
        <div className="activity-bar">
            <div className="activity-bar-items">
                {items.map(({ view, icon: Icon, label }) => {
                    const isActive = activeView === view;
                    return (
                        <button
                            key={view}
                            className={`activity-bar-item${isActive ? ' active' : ''}`}
                            onClick={() => setActiveView(view)}
                            title={label}
                        >
                            <Icon size={22} strokeWidth={1.8} />
                        </button>
                    );
                })}
            </div>
            <div className="activity-bar-bottom">
                <button
                    className="activity-bar-item"
                    onClick={toggleSidebar}
                    title={sidebarCollapsed ? 'Show Sidebar' : 'Hide Sidebar'}
                >
                    {sidebarCollapsed ? (
                        <ChevronRight size={20} strokeWidth={1.8} />
                    ) : (
                        <ChevronLeft size={20} strokeWidth={1.8} />
                    )}
                </button>
            </div>
        </div>
    );
};
