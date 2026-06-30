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
    applyDragMove: (taskId: string, targetStatus: string, targetIndex?: number) => void;
    revertDragMove: (taskId: string, originalStatus: string, originalOrder: number) => void;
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
        // Optimistic UI update before network call
        set(state => {
            const tasks = state.tasks.map(t => {
                if (t.id === id) {
                    return { ...t, ...data };
                }
                return t;
            });
            return { tasks };
        });

        const res = await fetch(`${API_BASE}/${id}`, {
            method: 'PATCH',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify(data),
        });
        if (!res.ok) {
            // Revert on failure
            await get().fetchTasks();
            throw new Error('Failed to update task');
        }
        // Quietly sync with server state
        await get().fetchTasks();
    },

    deleteTask: async (id) => {
        const res = await fetch(`${API_BASE}/${id}`, { method: 'DELETE' });
        if (!res.ok) throw new Error('Failed to delete task');
        await get().fetchTasks();
    },

    reorderTask: async (id, status, oldOrder, newOrder) => {
        // Optimistic UI update for same-column reorder
        set(state => {
            const tasks = state.tasks.map(t => ({ ...t }));
            const columnTasks = tasks.filter(t => t.status === status).sort((a, b) => a.order - b.order);
            const taskIdx = columnTasks.findIndex(t => t.id === id);

            if (taskIdx !== -1) {
                const [movedTask] = columnTasks.splice(taskIdx, 1);
                columnTasks.splice(newOrder, 0, movedTask);

                columnTasks.forEach((t, index) => {
                    t.order = index;
                });

                const updatedTasks = tasks.map(t => {
                    const updatedColTask = columnTasks.find(ct => ct.id === t.id);
                    return updatedColTask ? updatedColTask : t;
                });

                return { tasks: updatedTasks };
            }
            return state;
        });

        try {
            const res = await fetch(`${API_BASE}/${id}/reorder`, {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ status, oldOrder, newOrder }),
            });
            if (!res.ok) throw new Error('Failed to reorder task');
            await get().fetchTasks();
        } catch (err) {
            await get().fetchTasks(); // Revert state on error
            throw err;
        }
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

    applyDragMove: (taskId, targetStatus, targetIndex) => {
        set(state => {
            const tasks = state.tasks.map(t => ({ ...t })); // Prevent shallow mutations
            const task = tasks.find(t => t.id === taskId);
            if (!task) return state;

            const sourceStatus = task.status;
            task.status = targetStatus as Task['status'];

            // 1. Recalculate orders sequentially in the old source column
            const sourceTasks = tasks.filter(t => t.status === sourceStatus && t.id !== taskId)
                .sort((a, b) => a.order - b.order);
            sourceTasks.forEach((t, i) => {
                t.order = i;
            });

            // 2. Insert and recalculate orders sequentially in the target column
            const targetTasks = tasks.filter(t => t.status === targetStatus && t.id !== taskId)
                .sort((a, b) => a.order - b.order);

            if (targetIndex !== undefined && targetIndex !== null) {
                targetTasks.splice(targetIndex, 0, task);
            } else {
                targetTasks.push(task);
            }

            targetTasks.forEach((t, i) => {
                t.order = i;
            });

            // 3. Merge both updated columns back into the main state
            const updatedTasks = tasks.map(t => {
                const updatedSourceTask = sourceTasks.find(st => st.id === t.id);
                if (updatedSourceTask) return updatedSourceTask;
                const updatedTargetTask = targetTasks.find(tt => tt.id === t.id);
                if (updatedTargetTask) return updatedTargetTask;
                return t;
            });

            return { tasks: updatedTasks };
        });
    },

    revertDragMove: (taskId, originalStatus, originalOrder) => {
        set(state => {
            const taskIdx = state.tasks.findIndex(t => t.id === taskId);
            if (taskIdx === -1) return state;
            const tasks = [...state.tasks];
            tasks[taskIdx] = { ...tasks[taskIdx], status: originalStatus as Task['status'], order: originalOrder };
            return { tasks };
        });
    },
}));
