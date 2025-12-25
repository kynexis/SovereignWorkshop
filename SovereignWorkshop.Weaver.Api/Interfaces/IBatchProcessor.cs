using SovereignWorkshop.Core.Models.Weaver;

namespace SovereignWorkshop.Weaver.Api.Interfaces;

public interface IBatchProcessor
{
    Task<OperationStatusDto> StartMigrationAsync(string volumeContent, string? collectionNameHint = null, CancellationToken ct = default);
}