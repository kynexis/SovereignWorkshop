import React from 'react';
import type { Task } from '../types/task';
import { PRIORITY_COLORS } from '../types/task';

interface TaskCardProps {
    task: Task;
    onClick: () => void;
    onDragStart: (e: React.DragEvent) => void;
    draggable?: boolean;
}

export const TaskCard: React.FC<TaskCardProps> = ({ task, onClick, onDragStart, draggable = true }) => {
    const priorityColor = PRIORITY_COLORS[task.priority] || PRIORITY_COLORS.medium;

    return (
        <div
            draggable={draggable}
            onDragStart={onDragStart}
            onClick={onClick}
            className="kanban-card"
        >
            <div className="kanban-card-header">
                <span className="kanban-card-priority" style={{ backgroundColor: priorityColor }} />
                <span className="kanban-card-title">{task.title}</span>
            </div>
            {task.labels && task.labels.length > 0 && (
                <div className="kanban-card-labels">
                    {task.labels.map((label, i) => (
                        <span key={i} className="kanban-label-chip">{label}</span>
                    ))}
                </div>
            )}
            <div className="kanban-card-meta">
                {task.assignee && <span className="kanban-card-assignee">{task.assignee}</span>}
                {task.projectName && <span className="kanban-card-project">{task.projectName}</span>}
            </div>
        </div>
    );
};
