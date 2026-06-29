import React, { useCallback, useMemo, useState } from 'react';
import {
    DndContext,
    PointerSensor,
    TouchSensor,
    useSensor,
    useSensors,
    DragEndEvent,
    DragOverEvent,
} from '@dnd-kit/core';
import { SortableContext, verticalListSortingStrategy, useSortable } from '@dnd-kit/sortable';
import { CSS } from '@dnd-kit/utilities';
import { KANBAN_COLUMNS, type Task, type TaskUpdate } from '../types/task';
import { TaskCard } from './TaskCard';
import { TaskModal } from './TaskModal';
import { useTaskStore } from '../store/taskStore';
import { Plus } from 'lucide-react';

const SHOLDERS = 15;

export const KanbanBoard: React.FC = () => {
    const tasks = useTaskStore(state => state.tasks);
    const filters = useTaskStore(state => state.filters);
    const projects = useTaskStore(state => state.projects);
    const addTask = useTaskStore(state => state.addTask);
    const reorderTask = useTaskStore(state => state.reorderTask);
    const updateTask = useTaskStore(state => state.updateTask);

    const [modalOpen, setModalOpen] = useState(false);
    const [editingTask, setEditingTask] = useState<Task | null>(null);
    const [overId, setOverId] = useState<string | null>(null);

    const sensors = useSensors(
        useSensor(PointerSensor, { activationConstraint: { distance: SHOLDERS } }),
        useSensor(TouchSensor, { activationConstraint: { distance: SHOLDERS } })
    );

    const visibleColumns = KANBAN_COLUMNS.filter(col => filters.status.includes(col.key));
    const columnIds = useMemo(() => visibleColumns.map(c => c.key) as string[], [visibleColumns]);

    const getTasksForColumn = useCallback((status: string) => {
        return tasks
            .filter(t => t.status === status)
            .sort((a, b) => a.order - b.order);
    }, [tasks]);

    const handleDragOver = (e: DragOverEvent) => {
        setOverId(e.over?.id as string | null);
    };

    const handleDragEnd = async (e: DragEndEvent) => {
        setOverId(null);
        const { active, over } = e;
        if (!over) return;

        const activeId = active.id as string;
        const overId_ = over.id as string;

        const draggedTask = tasks.find(t => t.id === activeId);
        if (!draggedTask) return;

        const isColumnId = columnIds.includes(overId_);
        const targetTask = tasks.find(t => t.id === overId_);
        let targetStatus: string = draggedTask.status;

        if (isColumnId) {
            targetStatus = overId_;
        } else if (targetTask) {
            targetStatus = targetTask.status;
        }

        const targetStatusTyped = targetStatus as Task['status'];
        if (draggedTask.status === targetStatusTyped) {
            const columnTasks = getTasksForColumn(targetStatus);
            const oldIdx = columnTasks.findIndex(t => t.id === activeId);
            const newIdx = columnTasks.findIndex(t => t.id === overId_);
            if (oldIdx === -1 || newIdx === -1 || oldIdx === newIdx) return;

            try {
                await reorderTask(activeId, targetStatus, oldIdx, newIdx);
            } catch (err) {
                console.error('Reorder failed:', err);
            }
        } else {
            try {
                const update: TaskUpdate = { status: targetStatus as Task['status'] };
                await updateTask(activeId, update);
            } catch (err) {
                console.error('Move failed:', err);
            }
        }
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
        <DndContext sensors={sensors} onDragEnd={handleDragEnd} onDragOver={handleDragOver}>
            <div className="kanban-board">
                {visibleColumns.map(col => {
                    const columnTasks = getTasksForColumn(col.key);
                    return (
                        <div key={col.key} className="kanban-column">
                            <div className="kanban-column-header">
                                <span className="kanban-column-title">{col.label}</span>
                                <span className="kanban-column-count">{columnTasks.length}</span>
                            </div>
                            <div className="kanban-column-body">
                                <SortableContext items={columnTasks.map(t => t.id)} strategy={verticalListSortingStrategy}>
                                    {columnTasks.map(task => (
                                        <SortableTaskCard
                                            key={task.id}
                                            task={task}
                                            onClick={() => handleCardClick(task)}
                                            isDragging={overId === task.id}
                                        />
                                    ))}
                                </SortableContext>
                            </div>
                            <button className="kanban-add-btn" onClick={handleNewTask}>
                                <Plus size={16} /> Add
                            </button>
                        </div>
                    );
                })}
            </div>

            {modalOpen && (
                <TaskModal
                    task={editingTask}
                    projects={projects}
                    onSave={handleSave}
                    onClose={() => { setModalOpen(false); setEditingTask(null); }}
                />
            )}
        </DndContext>
    );
};

interface SortableTaskCardProps {
    task: Task;
    onClick: () => void;
    isDragging: boolean;
}

const SortableTaskCard: React.FC<SortableTaskCardProps> = ({ task, onClick, isDragging }) => {
    const { attributes, listeners, setNodeRef, transform, transition, isDragging: isSelfDragging } = useSortable({
        id: task.id,
    });

    const style = {
        transform: CSS.Transform.toString(transform),
        transition,
        opacity: isSelfDragging ? 0.5 : 1,
    };

    return (
        <div ref={setNodeRef} style={style} {...attributes}>
            <TaskCard
                task={task}
                onClick={onClick}
                listeners={listeners}
                isDragging={isSelfDragging}
            />
        </div>
    );
};
