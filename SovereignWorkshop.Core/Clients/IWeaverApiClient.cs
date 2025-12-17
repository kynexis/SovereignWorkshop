using SovereignWorkshop.Core.Models.Weaver;

namespace SovereignWorkshop.Core.Clients
{
    public interface IWeaverApiClient
    {
        Task<OperationStatusDto> StartMigrationFromContentAsync(string content, string? collectionNameHint, CancellationToken ct = default);
    }
}