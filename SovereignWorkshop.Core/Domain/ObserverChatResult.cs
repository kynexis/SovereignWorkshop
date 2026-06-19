namespace SovereignWorkshop.Core.Domain;

public record ObserverChatResult(
    string Response,
    int Iterations,
    bool HitMaxIterations);
