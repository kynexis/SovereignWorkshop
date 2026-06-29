export interface Task {
    id: string;
    projectName: string | null;
    title: string;
    description?: string;
    status: 'backlog' | 'todo' | 'in_progress' | 'review' | 'done' | 'abandoned';
    priority: 'low' | 'medium' | 'high' | 'critical';
    labels: string[];
    assignee?: string;
    order: number;
    createdUtc: string;
    updatedUtc?: string;
}

export interface TaskCreate {
    projectName?: string;
    title: string;
    description?: string;
    status: Task['status'];
    priority: Task['priority'];
    labels?: string[];
    assignee?: string;
}

export interface TaskUpdate {
    title?: string;
    description?: string;
    status?: Task['status'];
    priority?: Task['priority'];
    labels?: string[];
    assignee?: string;
    projectName?: string;
    order?: number;
}

export const KANBAN_COLUMNS: { key: Task['status']; label: string }[] = [
    { key: 'backlog', label: 'Backlog' },
    { key: 'todo', label: 'To Do' },
    { key: 'in_progress', label: 'In Progress' },
    { key: 'review', label: 'Review' },
    { key: 'done', label: 'Done' },
];

export const PRIORITY_COLORS: Record<Task['priority'], string> = {
    low: '#6b7280',
    medium: '#3b82f6',
    high: '#f59e0b',
    critical: '#ef4444',
};
