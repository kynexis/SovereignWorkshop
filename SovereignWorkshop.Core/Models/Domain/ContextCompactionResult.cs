using System.Collections.Generic;

namespace SovereignWorkshop.Core.Models.Domain;

/// <summary>
/// Result of a context compaction operation.
/// </summary>
public sealed record ContextCompactionResult(
    string Summary,
    List<int> RemovedIndices);
