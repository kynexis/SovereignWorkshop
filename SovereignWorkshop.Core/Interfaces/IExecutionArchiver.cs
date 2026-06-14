using SovereignWorkshop.Core.Domain;

namespace SovereignWorkshop.Core.Interfaces;

public interface IExecutionArchiver
{
    Task<ArchivalResult> ArchiveExecutionAsync(ActiveBlueprintState blueprint, CancellationToken ct = default);
}
