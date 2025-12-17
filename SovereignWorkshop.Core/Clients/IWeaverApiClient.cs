using SovereignWorkshop.Core.Models.Weaver;

namespace SovereignWorkshop.Core.Clients
{
    public interface IWeaverApiClient
    {
        Task<OperationStatusDto> StartMigrationFromContentAsync(string content, string? collectionNameHint, CancellationToken ct = default);
        
        Task<OperationStatusDto> PostMigrationMultipartAsync(string filePath, string? collectionNameHint, CancellationToken ct = default);

        Task<HttpResponseMessage> PostVolumeAsync(ArchiveVolumeDto volume, CancellationToken ct = default);
        
        // request System B to retrieve (if needed) + synthesize context for injection into chat.
        Task<SynthResponse> SynthesizeContextAsync(SynthRequest request, CancellationToken ct = default);
    }
}