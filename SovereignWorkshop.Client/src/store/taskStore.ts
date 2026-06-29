import { create } from 'zustand';
import type { Task, TaskCreate, TaskUpdate } from '../types/task';

interface TaskFilters {
    project: string | null;
    status: string[];
    showAbandoned: boolean;
}

interface TaskState {
    tasks: Task[];
    projects: string[];
    isLoading: boolean;
    filters: TaskFilters;

    fetchTasks: () => Promise<void>;
    addTask: (data: TaskCreate) => Promise<void>;
    updateTask: (id: string, data: TaskUpdate) => Promise<void>;
    deleteTask: (id: string) => Promise<void>;
    reorderTask: (id: string, status: string, oldOrder: number, newOrder: number) => Promise<void>;
    setFilters: (filters: Partial<TaskFilters>) => void;
    applySignalRUpdate: (task: Task) => void;
    applySignalRDelete: (id: string) => void;
}

const API_BASE = `${import.meta.env.VITE_API_BASE_URL || ''}/api/tasks`;

export const useTaskStore = create<TaskState>((set, get) => ({
    tasks: [],
    projects: [],
    isLoading: false,
    filters: {
        project: null,
        status: ['backlog', 'todo', 'in_progress', 'review', 'done'],
        showAbandoned: false,
    },

    fetchTasks: async () => {
        set({ isLoading: true });
        try {
            const { filters } = get();
            const params = new URLSearchParams();
            if (filters.project) params.set('project', filters.project);
            if (filters.showAbandoned) params.set('includeAbandoned', 'true');
            const res = await fetch(`${API_BASE}?${params}`);
            const tasks: Task[] = await res.json();
            set({
                tasks,
                projects: Array.from(new Set(tasks.map(t => t.projectName).filter(Boolean) as string[])).sort(),
            });
        } finally {
            set({ isLoading: false });
        }
    },

    addTask: async (data) => {
        const res = await fetch(API_BASE, {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify(data),
        });
        if (!res.ok) throw new Error('Failed to create task');
        await get().fetchTasks();
    },

    updateTask: async (id, data) => {
        const res = await fetch(`${API_BASE}/${id}`, {
            method: 'PATCH',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify(data),
        });
        if (!res.ok) throw new Error('Failed to update task');
        await get().fetchTasks();
    },

    deleteTask: async (id) => {
        const res = await fetch(`${API_BASE}/${id}`, { method: 'DELETE' });
        if (!res.ok) throw new Error('Failed to delete task');
        await get().fetchTasks();
    },

    reorderTask: async (id, status, oldOrder, newOrder) => {
        const res = await fetch(`${API_BASE}/${id}/reorder`, {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ status, oldOrder, newOrder }),
        });
        if (!res.ok) throw new Error('Failed to reorder task');
        await get().fetchTasks();
    },

    setFilters: (partial) => {
        set(state => ({ filters: { ...state.filters, ...partial } }));
        get().fetchTasks();
    },

    applySignalRUpdate: (task) => {
        set(state => {
            const idx = state.tasks.findIndex(t => t.id === task.id);
            if (idx >= 0) {
                const updated = [...state.tasks];
                updated[idx] = task;
                return { tasks: updated };
            }
            return { tasks: [...state.tasks, task] };
        });
    },

    applySignalRDelete: (id) => {
        set(state => ({ tasks: state.tasks.filter(t => t.id !== id) }));
    },
}));
