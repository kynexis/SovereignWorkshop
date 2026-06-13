namespace SovereignWorkshop.Core.Interfaces;

public interface ISlotStateManager
{
    Task SaveSlotStateAsync(int slotId, string snapshotFilename, CancellationToken cancellationToken = default);
    Task LoadSlotStateAsync(int slotId, string snapshotFilename, CancellationToken cancellationToken = default);
    Task ResetSlotAsync(int slotId, CancellationToken cancellationToken = default);
}
