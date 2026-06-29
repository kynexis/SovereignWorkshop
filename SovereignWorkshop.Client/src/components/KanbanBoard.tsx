import React, { useCallback, useRef } from 'react';
import { KANBAN_COLUMNS, type Task, type TaskUpdate } from '../types/task';
import { TaskCard } from './TaskCard';
import { TaskModal } from './TaskModal';
import { useTaskStore } from '../store/taskStore';
import { Plus } from 'lucide-react';

export const KanbanBoard: React.FC = () => {
    const tasks = useTaskStore(state => state.tasks);
    const filters = useTaskStore(state => state.filters);
    const projects = useTaskStore(state => state.projects);
    const addTask = useTaskStore(state => state.addTask);
    const reorderTask = useTaskStore(state => state.reorderTask);
    const updateTask = useTaskStore(state => state.updateTask);

    const [modalOpen, setModalOpen] = React.useState(false);
    const [editingTask, setEditingTask] = React.useState<Task | null>(null);
    const [dragging, setDragging] = React.useState<{ taskId: string; fromStatus: string; fromOrder: number } | null>(null);
    const dragOverRef = useRef<{ status: string; index: number } | null>(null);

    const visibleColumns = KANBAN_COLUMNS.filter(col => filters.status.includes(col.key));

    const getTasksForColumn = useCallback((status: string) => {
        return tasks
            .filter(t => t.status === status)
            .sort((a, b) => a.order - b.order);
    }, [tasks]);

    const handleDragStart = (task: Task) => {
        setDragging({ taskId: task.id, fromStatus: task.status, fromOrder: task.order });
    };

    const handleDragOver = (e: React.DragEvent, status: string, index: number) => {
        e.preventDefault();
        dragOverRef.current = { status, index };
    };

    const handleDrop = async (e: React.DragEvent) => {
        e.preventDefault();
        if (!dragging || !dragOverRef.current) return;

        const { status: dropStatus, index: dropIndex } = dragOverRef.current;
        const columnTasks = getTasksForColumn(dropStatus);

        if (columnTasks.length === 0) {
            setDragging(null);
            dragOverRef.current = null;
            return;
        }

        const draggedTask = tasks.find(t => t.id === dragging.taskId);
        if (!draggedTask) {
            setDragging(null);
            dragOverRef.current = null;
            return;
        }

        if (dragging.fromStatus === dropStatus) {
            const oldOrder = dragging.fromOrder;
            const withoutDragged = columnTasks.filter(t => t.id !== dragging.taskId);
            withoutDragged.splice(dropIndex, 0, draggedTask);
            const newOrder = withoutDragged.indexOf(draggedTask);
            try {
                await reorderTask(dragging.taskId, dropStatus, oldOrder, newOrder);
            } catch (err) {
                console.error('Reorder failed:', err);
            }
        } else {
            try {
                const update: TaskUpdate = { status: dropStatus as Task['status'] };
                await updateTask(dragging.taskId, update);
            } catch (err) {
                console.error('Move failed:', err);
            }
        }

        setDragging(null);
        dragOverRef.current = null;
    };

    const handleCardClick = (task: Task) => {
        setEditingTask(task);
        setModalOpen(true);
    };

    const handleNewTask = () => {
        setEditingTask(null);
        setModalOpen(true);
    };

    const handleSave = async (data: any) => {
        if (editingTask) {
            await updateTask(editingTask.id, data);
        } else {
            await addTask(data);
        }
        setModalOpen(false);
        setEditingTask(null);
    };

    return (
        <div className="kanban-board">
            {visibleColumns.map(col => {
                const columnTasks = getTasksForColumn(col.key);
                return (
                    <div
                        key={col.key}
                        className="kanban-column"
                        onDragOver={(e) => handleDragOver(e, col.key, columnTasks.length)}
                        onDrop={handleDrop}
                    >
                        <div className="kanban-column-header">
                            <span className="kanban-column-title">{col.label}</span>
                            <span className="kanban-column-count">{columnTasks.length}</span>
                        </div>
                        <div className="kanban-column-body">
                            {columnTasks.map((task, idx) => (
                                <div
                                    key={task.id}
                                    onDragOver={(e) => handleDragOver(e, col.key, idx)}
                                    onDrop={handleDrop}
                                >
                                    <TaskCard
                                        task={task}
                                        onClick={() => handleCardClick(task)}
                                        onDragStart={() => handleDragStart(task)}
                                    />
                                </div>
                            ))}
                        </div>
                        <button
                            className="kanban-add-btn"
                            onClick={handleNewTask}
                        >
                            <Plus size={16} /> Add
                        </button>
                    </div>
                );
            })}

            {modalOpen && (
                <TaskModal
                    task={editingTask}
                    projects={projects}
                    onSave={handleSave}
                    onClose={() => { setModalOpen(false); setEditingTask(null); }}
                />
            )}
        </div>
    );
};
