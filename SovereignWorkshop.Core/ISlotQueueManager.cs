namespace SovereignWorkshop.Core
{
    public enum SlotQueuePriority
    {
        High,
        Normal
    }

    public interface ISlotQueueManager : IDisposable
    {
        // Enqueue a simple delegate that receives a CancellationToken.
        Task EnqueueAsync(int slotId, Func<CancellationToken, Task> work, SlotQueuePriority priority = SlotQueuePriority.Normal, CancellationToken cancellationToken = default);

        // Enqueue a scoped work delegate (provides IServiceProvider for scoped resolution).
        Task EnqueueScopedAsync(int slotId, Func<IServiceProvider, CancellationToken, Task> scopedWork, SlotQueuePriority priority = SlotQueuePriority.Normal, CancellationToken cancellationToken = default);

        // Enqueue work that returns a result, serialized per-slot.
        Task<T> EnqueueWithResultAsync<T>(int slotId, Func<CancellationToken, Task<T>> work, SlotQueuePriority priority = SlotQueuePriority.Normal, CancellationToken cancellationToken = default);

        // Diagnostics
        int GetQueueLength(int slotId);
        bool IsSlotRegistered(int slotId);
    }
}