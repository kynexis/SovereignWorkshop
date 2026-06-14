using System.Collections.Generic;

namespace SovereignWorkshop.Core.Domain;

public enum ErrorClassification
{
    Tactical,
    Structural,
    Environmental,
    Unknown
}

public class ErrorAnalysisResult
{
    public ErrorClassification Classification { get; set; } = ErrorClassification.Unknown;
    public string SuggestedStrategy { get; set; } = string.Empty;
    public List<string> AffectedFiles { get; set; } = new();
    public float Confidence { get; set; } = 0f;
    public bool EscalatedToLLM { get; set; } = false;
    public string? LLMNotes { get; set; }
}
