namespace SovereignWorkshop.Core.Domain;

public record ExplorerResult(
    string TargetSymbol,
    string ResolvedPath,
    string Declaration,
    List<ExplorerDependency> Dependencies,
    List<string> Signatures);

public record ExplorerDependency(
    string Name,
    string Resolution);
