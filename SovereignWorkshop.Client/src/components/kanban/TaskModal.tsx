import React, { useEffect, useRef } from 'react';
import type { Task, TaskCreate, TaskUpdate } from '../../types/task';

interface TaskModalProps {
    task?: Task | null;
    projects: string[];
    onSave: (data: TaskCreate | TaskUpdate) => void;
    onClose: () => void;
    onDelete?: (id: string) => void;
    defaultStatus?: string;
}

const STATUSES = ['backlog', 'todo', 'in_progress', 'review', 'done', 'abandoned'];
const PRIORITIES = ['low', 'medium', 'high', 'critical'];

export const TaskModal: React.FC<TaskModalProps> = ({
                                                        task,
                                                        projects,
                                                        onSave,
                                                        onClose,
                                                        onDelete,
                                                        defaultStatus
                                                    }) => {
    const isEdit = !!task;
    const titleRef = useRef<HTMLInputElement>(null);

    const [title, setTitle] = React.useState(task?.title ?? '');
    const [description, setDescription] = React.useState(task?.description ?? '');

    const [status, setStatus] = React.useState<Task['status']>(
        task?.status ?? (defaultStatus as Task['status']) ?? 'backlog'
    );
    const [priority, setPriority] = React.useState<Task['priority']>(task?.priority ?? 'medium');
    const [labelsStr, setLabelsStr] = React.useState(task?.labels?.join(', ') ?? '');
    const [assignee, setAssignee] = React.useState(task?.assignee ?? '');
    const [projectName, setProjectName] = React.useState(task?.projectName ?? '');

    useEffect(() => {
        titleRef.current?.focus();
    }, []);

    useEffect(() => {
        const handleEsc = (e: KeyboardEvent) => {
            if (e.key === 'Escape') onClose();
        };
        window.addEventListener('keydown', handleEsc);
        return () => window.removeEventListener('keydown', handleEsc);
    }, [onClose]);

    const handleSave = () => {
        if (!title.trim()) return;
        const labels = labelsStr.split(',').map(l => l.trim()).filter(Boolean);
        onSave({
            title: title.trim(),
            description: description.trim() || undefined,
            status,
            priority,
            labels,
            assignee: assignee.trim() || undefined,
            projectName: projectName.trim() || undefined,
        });
    };

    const handleBackdropClick = (e: React.MouseEvent) => {
        if (e.target === e.currentTarget) onClose();
    };

    return (
        <div className="modal-backdrop" onClick={handleBackdropClick}>
            <div className="modal-content task-modal">
                <div className="task-modal-header">
                    <h3>{isEdit ? 'Edit Task' : 'New Task'}</h3>
                    <button className="task-modal-close" onClick={onClose}>&times;</button>
                </div>

                <div className="task-modal-body">
                    <div className="task-form-field">
                        <label>Title *</label>
                        <input
                            ref={titleRef}
                            type="text"
                            value={title}
                            onChange={e => setTitle(e.target.value)}
                            placeholder="Task title"
                        />
                    </div>

                    <div className="task-form-field">
                        <label>Project</label>
                        <input
                            type="text"
                            value={projectName}
                            onChange={e => setProjectName(e.target.value)}
                            placeholder="Project name"
                            list="project-list"
                        />
                        <datalist id="project-list">
                            {projects.map(p => <option key={p} value={p} />)}
                        </datalist>
                    </div>

                    <div className="task-form-row">
                        <div className="task-form-field task-form-half">
                            <label>Status</label>
                            <select value={status} onChange={e => setStatus(e.target.value as Task['status'])}>
                                {STATUSES.map(s => (
                                    <option key={s} value={s}>{s.replace('_', ' ').replace(/\b\w/g, c => c.toUpperCase())}</option>
                                ))}
                            </select>
                        </div>
                        <div className="task-form-field task-form-half">
                            <label>Priority</label>
                            <select value={priority} onChange={e => setPriority(e.target.value as Task['priority'])}>
                                {PRIORITIES.map(p => (
                                    <option key={p} value={p}>{p.charAt(0).toUpperCase() + p.slice(1)}</option>
                                ))}
                            </select>
                        </div>
                    </div>

                    <div className="task-form-row">
                        <div className="task-form-field task-form-half">
                            <label>Assignee</label>
                            <input
                                type="text"
                                value={assignee}
                                onChange={e => setAssignee(e.target.value)}
                                placeholder="Assign to"
                            />
                        </div>
                        <div className="task-form-field task-form-half">
                            <label>Labels</label>
                            <input
                                type="text"
                                value={labelsStr}
                                onChange={e => setLabelsStr(e.target.value)}
                                placeholder="bug, feature, urgent"
                            />
                        </div>
                    </div>

                    <div className="task-form-field">
                        <label>Description</label>
                        <textarea
                            value={description}
                            onChange={e => setDescription(e.target.value)}
                            placeholder="Details..."
                            rows={4}
                        />
                    </div>
                </div>

                <div className="task-modal-footer">
                    {isEdit && task && onDelete && (
                        <button
                            className="btn-danger"
                            onClick={() => onDelete(task.id)}
                        >
                            Delete
                        </button>
                    )}
                    <button className="btn-ghost" onClick={onClose}>Cancel</button>
                    <button
                        className="btn-primary"
                        onClick={handleSave}
                        disabled={!title.trim()}
                    >
                        {isEdit ? 'Save' : 'Create'}
                    </button>
                </div>
            </div>
        </div>
    );
};