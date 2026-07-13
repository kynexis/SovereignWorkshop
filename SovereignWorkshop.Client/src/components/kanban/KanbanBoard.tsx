import React, { useCallback, useMemo, useRef, useState } from 'react';
import {
    DndContext,
    PointerSensor,
    TouchSensor,
    useSensor,
    useSensors,
    DragStartEvent,
    DragEndEvent,
    DragOverEvent,
    DragOverlay,
    closestCorners,
    useDroppable,
    pointerWithin,
} from '@dnd-kit/core';
import { SortableContext, verticalListSortingStrategy, useSortable } from '@dnd-kit/sortable';
import { CSS } from '@dnd-kit/utilities';
import { KANBAN_COLUMNS, type Task } from '../../types/task';
import { TaskCard } from './TaskCard';
import { TaskModal } from './TaskModal';
import { useTaskStore } from '../../store/taskStore';
import { Plus } from 'lucide-react';

const SHOULDERS = 15;

export const KanbanBoard: React.FC = () => {
    const tasks = useTaskStore(state => state.tasks);
    const filters = useTaskStore(state => state.filters);
    const projects = useTaskStore(state => state.projects);
    const addTask = useTaskStore(state => state.addTask);
    const reorderTask = useTaskStore(state => state.reorderTask);
    const updateTask = useTaskStore(state => state.updateTask);
    const deleteTask = useTaskStore(state => state.deleteTask);
    const applyDragMove = useTaskStore(state => state.applyDragMove);
    const revertDragMove = useTaskStore(state => state.revertDragMove);

    const [modalOpen, setModalOpen] = useState(false);
    const [editingTask, setEditingTask] = useState<Task | null>(null);
    const [defaultStatus, setDefaultStatus] = useState<string>('backlog');
    const [activeTask, setActiveTask] = useState<Task | null>(null);

    const sourceColumnRef = useRef<string | null>(null);
    const originalColumnRef = useRef<string | null>(null);

    const sensors = useSensors(
        useSensor(PointerSensor, { activationConstraint: { distance: SHOULDERS } }),
        useSensor(TouchSensor, { activationConstraint: { distance: SHOULDERS } })
    );

    const visibleColumns = KANBAN_COLUMNS.filter(col => filters.status.includes(col.key));
    const columnIds = useMemo(() => visibleColumns.map(c => c.key) as string[], [visibleColumns]);

    // Project name is hidden on cards if a specific project is selected in the UI sidebar
    const showProjectName = !filters.project;

    const collisionDetectionStrategy = useCallback((args: any) => {
        const pointerCollisions = pointerWithin(args);
        if (pointerCollisions && pointerCollisions.length > 0) {
            return pointerCollisions;
        }
        return closestCorners(args);
    }, []);

    const getTasksForColumn = useCallback((status: string) => {
        return tasks
            .filter(t => t.status === status)
            .sort((a, b) => a.order - b.order);
    }, [tasks]);

    const handleDragStart = (e: DragStartEvent) => {
        const task = tasks.find(t => t.id === e.active.id);
        if (task) {
            setActiveTask(task);
            sourceColumnRef.current = task.status;
            originalColumnRef.current = task.status;
        }
    };

    const handleDragOver = (e: DragOverEvent) => {
        const { active: activeEl, over } = e;
        if (!over || !sourceColumnRef.current) return;

        const activeTask_ = tasks.find(t => t.id === activeEl.id);
        if (!activeTask_) return;

        const overTask = tasks.find(t => t.id === over.id);

        let targetStatus: string | null = null;
        let targetIndex: number | undefined;

        if (overTask) {
            targetStatus = overTask.status;
            const targetColumnTasks = getTasksForColumn(targetStatus);
            targetIndex = targetColumnTasks.findIndex(t => t.id === overTask.id);
        } else if (columnIds.includes(over.id as string)) {
            targetStatus = over.id as string;
        }

        if (targetStatus && activeTask_.status !== targetStatus) {
            applyDragMove(activeEl.id as string, targetStatus, targetIndex);
            sourceColumnRef.current = targetStatus;
        }
    };

    const handleDragEnd = async (e: DragEndEvent) => {
        const { active: activeEl, over } = e;
        setActiveTask(null);

        const originalColumn = originalColumnRef.current;
        if (!originalColumn) {
            sourceColumnRef.current = null;
            originalColumnRef.current = null;
            return;
        }

        const activeTask_ = tasks.find(t => t.id === activeEl.id);
        if (!activeTask_) {
            sourceColumnRef.current = null;
            originalColumnRef.current = null;
            return;
        }

        if (!over) {
            if (activeTask_.status !== originalColumn) {
                revertDragMove(activeEl.id as string, originalColumn, activeTask_.order);
            }
            sourceColumnRef.current = null;
            originalColumnRef.current = null;
            return;
        }

        const overTask = tasks.find(t => t.id === over.id);
        let targetStatus: string | null = null;
        let targetIndex: number | undefined;

        if (overTask) {
            targetStatus = overTask.status;
            const targetColumnTasks = getTasksForColumn(targetStatus);
            targetIndex = targetColumnTasks.findIndex(t => t.id === overTask.id);
        } else if (columnIds.includes(over.id as string)) {
            targetStatus = over.id as string;
        }

        if (!targetStatus) {
            if (activeTask_.status !== originalColumn) {
                revertDragMove(activeEl.id as string, originalColumn, activeTask_.order);
            }
            sourceColumnRef.current = null;
            originalColumnRef.current = null;
            return;
        }

        if (originalColumn === targetStatus) {
            const currentColumnTasks = getTasksForColumn(targetStatus);
            const oldIdx = currentColumnTasks.findIndex(t => t.id === activeEl.id);
            if (oldIdx === -1 || targetIndex === undefined || oldIdx === targetIndex) {
                sourceColumnRef.current = null;
                originalColumnRef.current = null;
                return;
            }
            try {
                await reorderTask(activeEl.id as string, targetStatus, oldIdx, targetIndex);
            } catch (err) {
                console.error('Reorder failed:', err);
            }
        } else {
            try {
                await updateTask(activeEl.id as string, {
                    status: targetStatus as Task['status'],
                    order: targetIndex ?? 0
                });
            } catch (err) {
                console.error('Move failed:', err);
            }
        }

        sourceColumnRef.current = null;
        originalColumnRef.current = null;
    };

    const handleDragCancel = () => {
        const originalColumn = originalColumnRef.current;
        const activeId = activeTask?.id;

        setActiveTask(null);

        if (originalColumn && activeId) {
            const state = useTaskStore.getState();
            const task = state.tasks.find(t => t.id === activeId);
            if (task && task.status !== originalColumn) {
                revertDragMove(task.id, originalColumn, task.order);
            }
        }
        sourceColumnRef.current = null;
        originalColumnRef.current = null;
    };

    const handleCardClick = (task: Task) => {
        setEditingTask(task);
        setModalOpen(true);
    };

    const handleNewTask = (status: string) => {
        setEditingTask(null);
        setDefaultStatus(status);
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

    const handleDelete = async (id: string) => {
        if (window.confirm('Are you sure you want to delete this task?')) {
            try {
                await deleteTask(id);
                setModalOpen(false);
                setEditingTask(null);
            } catch (err) {
                console.error('Deletion failed:', err);
            }
        }
    };

    return (
        <DndContext
            sensors={sensors}
            collisionDetection={collisionDetectionStrategy}
            onDragStart={handleDragStart}
            onDragOver={handleDragOver}
            onDragEnd={handleDragEnd}
            onDragCancel={handleDragCancel}
        >
            <div className="kanban-board">
                {visibleColumns.map(col => {
                    const columnTasks = getTasksForColumn(col.key);
                    return (
                        <KanbanColumn
                            key={col.key}
                            col={col}
                            columnTasks={columnTasks}
                            onCardClick={handleCardClick}
                            onNewTask={handleNewTask}
                            showProjectName={showProjectName}
                        />
                    );
                })}
            </div>

            <DragOverlay>
                {activeTask ? (
                    <div className="kanban-card-dragging">
                        <TaskCard task={activeTask} onClick={() => {}} showProjectName={showProjectName} />
                    </div>
                ) : null}
            </DragOverlay>

            {modalOpen && (
                <TaskModal
                    task={editingTask}
                    projects={projects}
                    onSave={handleSave}
                    onClose={() => setModalOpen(false)}
                    onDelete={handleDelete}
                    defaultStatus={defaultStatus}
                />
            )}
        </DndContext>
    );
};

interface KanbanColumnProps {
    col: typeof KANBAN_COLUMNS[0];
    columnTasks: Task[];
    onCardClick: (task: Task) => void;
    onNewTask: (status: string) => void;
    showProjectName: boolean;
}

const KanbanColumn: React.FC<KanbanColumnProps> = ({
                                                       col,
                                                       columnTasks,
                                                       onCardClick,
                                                       onNewTask,
                                                       showProjectName,
                                                   }) => {
    const { setNodeRef } = useDroppable({
        id: col.key,
    });

    return (
        <div ref={setNodeRef} className="kanban-column">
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
                            onClick={() => onCardClick(task)}
                            showProjectName={showProjectName}
                        />
                    ))}
                </SortableContext>
            </div>
            <button className="kanban-add-btn" onClick={() => onNewTask(col.key)}>
                <Plus size={16} /> Add
            </button>
        </div>
    );
};

interface SortableTaskCardProps {
    task: Task;
    onClick: () => void;
    showProjectName: boolean;
}

const SortableTaskCard: React.FC<SortableTaskCardProps> = ({ task, onClick, showProjectName }) => {
    const { attributes, listeners, setNodeRef, transform, transition, isDragging } = useSortable({
        id: task.id,
    });

    const style = {
        transform: CSS.Transform.toString(transform),
        transition,
        opacity: isDragging ? 0.3 : 1,
    };

    return (
        <div ref={setNodeRef} style={style} {...attributes}>
            <TaskCard
                task={task}
                onClick={onClick}
                listeners={listeners}
                showProjectName={showProjectName}
            />
        </div>
    );
};