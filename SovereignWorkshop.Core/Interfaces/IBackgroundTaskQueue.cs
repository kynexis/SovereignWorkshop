namespace SovereignWorkshop.Core.Interfaces;

// Simple background task queue contract for background/async work.
public interface IBackgroundTaskQueue
{
    // Enqueue a work item to run in background. Returns when the item has been accepted into the queue.
    Task EnqueueAsync(Func<CancellationToken, Task> workItem);

    // Enqueue a work item that requires a scoped IServiceProvider. The queue will create a scope
    // and pass the IServiceProvider for that scope into the delegate when it executes the job.
    Task EnqueueScopedAsync(Func<IServiceProvider, CancellationToken, Task> workItem);

    // Dequeue a work item. The worker will call this to receive the next unit of work.
    Task<Func<CancellationToken, Task>?> DequeueAsync(CancellationToken cancellationToken);

    // Return current approximate queue length (number of pending work items).
    int GetQueuedCount();

    // Wait until the queue becomes empty (or the provided cancellation token fires).
    Task WaitForEmptyAsync(CancellationToken cancellationToken);

    // Record an exception in the recent-errors buffer for observability.
    void ReportError(Exception ex);

    // Return recent errors as strings (most recent first).
    IEnumerable<string> GetRecentErrors();
    
    // Clear the in-memory recent-errors buffer.
    void ClearRecentErrors();
}