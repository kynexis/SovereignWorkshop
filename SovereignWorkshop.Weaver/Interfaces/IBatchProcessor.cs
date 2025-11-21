using SovereignWorkshop.Core.Models.Weaver;

namespace SovereignWorkshop.Weaver.Interfaces;

public interface IBatchProcessor
{
    Task<OperationStatusDto> StartMigrationAsync(string volumeContent, string? collectionNameHint = null, CancellationToken ct = default);
}