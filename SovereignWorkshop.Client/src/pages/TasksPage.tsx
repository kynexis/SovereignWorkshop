import React, { useEffect } from 'react';
import { KanbanBoard } from '../components/kanban/KanbanBoard';
import { useTaskStore } from '../store/taskStore';

export const TasksPage: React.FC = () => {
    const fetchTasks = useTaskStore(state => state.fetchTasks);

    useEffect(() => {
        fetchTasks();
    }, []);

    return (
        <div className="tasks-page">
            <KanbanBoard />
        </div>
    );
};
