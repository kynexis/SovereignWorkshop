import React from 'react';
import type { Task } from '../types/task';
import { PRIORITY_COLORS } from '../types/task';

interface TaskCardProps {
    task: Task;
    onClick: () => void;
    listeners?: React.HTMLAttributes<HTMLElement>;
    isDragging?: boolean;
}

export const TaskCard: React.FC<TaskCardProps> = ({ task, onClick, listeners, isDragging }) => {
    const priorityColor = PRIORITY_COLORS[task.priority] || PRIORITY_COLORS.medium;

    return (
        <div
            className={`kanban-card${isDragging ? ' kanban-card-dragging' : ''}`}
            onClick={onClick}
            {...listeners}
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
