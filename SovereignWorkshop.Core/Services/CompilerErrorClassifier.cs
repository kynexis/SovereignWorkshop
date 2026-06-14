using System.Collections.Generic;
using System.Linq;
using SovereignWorkshop.Core.Domain;

namespace SovereignWorkshop.Core.Services;

public class CompilerErrorClassifier
{
    static readonly Dictionary<string, (ErrorClassification Classification, string Strategy, float Confidence)> ErrorRules =
        new()
        {
            // Syntax / punctuation errors — Tactical, high confidence
            { "CS1002", (ErrorClassification.Tactical, "Insert missing semicolon at the indicated location.", 0.95f) },
            { "CS1003", (ErrorClassification.Tactical, "Fix syntax error: check for missing or extra parentheses, brackets, or commas.", 0.9f) },
            { "CS1026", (ErrorClassification.Tactical, "Insert missing closing parenthesis ')'.", 0.95f) },
            { "CS1022", (ErrorClassification.Tactical, "Type declaration is missing a modifier (public, private, internal, protected) or is misplaced.", 0.85f) },
            { "CS1513", (ErrorClassification.Tactical, "Insert missing closing brace '}'.", 0.95f) },
            { "CS1525", (ErrorClassification.Tactical, "Invalid expression term: check for misplaced operators or invalid syntax in expression.", 0.85f) },
            { "CS8124", (ErrorClassification.Tactical, "Tuple must contain more than one entry: add at least two elements.", 0.9f) },
            { "CS8604", (ErrorClassification.Tactical, "Possible null reference argument: add null check or null-forgiving operator.", 0.85f) },
            { "CS8600", (ErrorClassification.Tactical, "Possible null reference assignment: add null check or configure nullable context.", 0.85f) },
            { "CS8602", (ErrorClassification.Tactical, "Possible dereference of null reference: add null check before access.", 0.85f) },
            { "CS0161", (ErrorClassification.Tactical, "Not all code paths return a value: add return statement or throw exception.", 0.9f) },
            { "CS0165", (ErrorClassification.Tactical, "Use of unassigned local variable: initialize the variable before use.", 0.9f) },
            { "CS0266", (ErrorClassification.Tactical, "Implicit conversion error: add explicit cast between types.", 0.9f) },
            { "CS0029", (ErrorClassification.Tactical, "Implicit conversion error: cannot convert type. Add explicit cast or fix type mismatch.", 0.9f) },
            { "CS0118", (ErrorClassification.Tactical, "Type/variable name conflict: rename the conflicting identifier or use fully qualified name.", 0.85f) },

            // Namespace / using errors — Tactical
            { "CS0246", (ErrorClassification.Tactical, "Type or namespace name not found: add the correct using directive or check the type name spelling.", 0.9f) },
            { "CS0103", (ErrorClassification.Tactical, "The name does not exist in the current context: check spelling, add using directive, or verify the variable is in scope.", 0.85f) },
            { "CS0117", (ErrorClassification.Tactical, "The type does not contain a definition for the member: check spelling, verify the extension method is imported, or check the correct type.", 0.85f) },
            { "CS1061", (ErrorClassification.Tactical, "Type does not contain a definition for the member: check spelling, verify namespace, or add the missing using directive.", 0.85f) },

            // Structural / interface / inheritance errors — escalate to LLM
            { "CS0534", (ErrorClassification.Structural, "Does not implement inherited abstract member: the class must implement all abstract members from its base class.", 0.7f) },
            { "CS0738", (ErrorClassification.Structural, "Interface implementation mismatch: type does not implement interface member. Check method signatures match exactly.", 0.7f) },
            { "CS0737", (ErrorClassification.Structural, "Conflicting access modifiers in explicit interface implementation.", 0.7f) },
            { "CS0538", (ErrorClassification.Structural, "Class cannot implement interface due to protected modifier conflict.", 0.7f) },
            { "CS0540", (ErrorClassification.Structural, "Ambiguous inheritance: new constraint must match the implemented interface.", 0.7f) },
            { "CS0535", (ErrorClassification.Structural, "Does not implement interface member: add the missing member with the exact signature from the interface.", 0.7f) },
            { "CS0726", (ErrorClassification.Structural, "Invalid variance: type parameter must be invariant, covariant, or contravariant.", 0.7f) },
            { "CS1668", (ErrorClassification.Structural, "Duplicate 'Func' attribute: remove the duplicate attribute.", 0.8f) },
            { "CS0111", (ErrorClassification.Structural, "Type already defines a member with the same name: remove duplicate or rename.", 0.8f) },
            { "CS0102", (ErrorClassification.Structural, "The type already contains a definition for the field: remove duplicate or rename.", 0.8f) },

            // Async / await — Tactical
            { "CS1983", (ErrorClassification.Tactical, "The await operator can only be used within an async method: add 'async' modifier.", 0.95f) },
            { "CS4034", (ErrorClassification.Tactical, "The result of an await expression can only be assigned to a variable with an implicitly declared type: use 'var' or the correct type.", 0.9f) },
            { "CS1996", (ErrorClassification.Tactical, "Cannot await void: the awaited method must return Task or Task<T>.", 0.9f) },

            // Return type mismatch — Tactical
            { "CS0123", (ErrorClassification.Tactical, "No overload matches delegate: check method signature against delegate type.", 0.9f) },
            { "CS0122", (ErrorClassification.Tactical, "Member is inaccessible due to protection level: change access modifier or use public/internal member.", 0.85f) },
        };

    /// <summary>
    /// Classifies a list of compiler errors using deterministic heuristic rules.
    /// Returns Tactical or Environmental results for known patterns.
    /// Returns Unknown classification for unrecognized errors (should escalate to LLM).
    /// </summary>
    public ErrorAnalysisResult Classify(List<CompilerError> errors)
    {
        if (errors == null || errors.Count == 0)
        {
            return new ErrorAnalysisResult
            {
                Classification = ErrorClassification.Unknown,
                SuggestedStrategy = "No errors to classify.",
                Confidence = 1f
            };
        }

        var affectedFiles = errors
            .Select(e => e.FilePath)
            .Where(f => !string.IsNullOrEmpty(f))
            .Distinct()
            .ToList();

        // Try to match each error code against the rules
        var matches = new List<(CompilerError Error, ErrorClassification Classification, string Strategy, float Confidence)>();

        foreach (var error in errors)
        {
            if (ErrorRules.TryGetValue(error.ErrorCode, out var rule))
            {
                matches.Add((error, rule.Classification, rule.Strategy, rule.Confidence));
            }
        }

        if (matches.Count == 0)
        {
            // No heuristic matches — escalate to LLM
            return new ErrorAnalysisResult
            {
                Classification = ErrorClassification.Unknown,
                SuggestedStrategy = "No heuristic match found. Escalate to Observer LLM for analysis.",
                AffectedFiles = affectedFiles,
                Confidence = 0f,
                EscalatedToLLM = false
            };
        }

        // If any error is Structural, classify as Structural (escalate to LLM)
        bool hasStructural = matches.Any(m => m.Classification == ErrorClassification.Structural);

        if (hasStructural)
        {
            var structuralStrategies = matches
                .Select(m => m.Strategy)
                .Distinct()
                .ToList();

            return new ErrorAnalysisResult
            {
                Classification = ErrorClassification.Structural,
                SuggestedStrategy = "Structural mismatch detected. Escalate to Observer LLM for architectural analysis. " +
                    string.Join("; ", structuralStrategies),
                AffectedFiles = affectedFiles,
                Confidence = matches.Average(m => m.Confidence),
                EscalatedToLLM = false
            };
        }

        // All Tactical — return combined strategy
        var strategies = matches
            .Select(m => m.Strategy)
            .Distinct()
            .ToList();

        return new ErrorAnalysisResult
        {
            Classification = ErrorClassification.Tactical,
            SuggestedStrategy = string.Join("; ", strategies),
            AffectedFiles = affectedFiles,
            Confidence = matches.Average(m => m.Confidence),
            EscalatedToLLM = false
        };
    }
}
