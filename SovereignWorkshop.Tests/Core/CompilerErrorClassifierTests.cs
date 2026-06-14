using System.Collections.Generic;
using SovereignWorkshop.Core.Domain;
using SovereignWorkshop.Core.Services;
using Xunit;

namespace SovereignWorkshop.Tests.Core;

public class CompilerErrorClassifierTests
{
    readonly CompilerErrorClassifier _classifier;

    public CompilerErrorClassifierTests()
    {
        _classifier = new CompilerErrorClassifier();
    }

    [Fact]
    public void Classify_CS1002_MissingSemicolon_ReturnsTactical()
    {
        var errors = new List<CompilerError>
        {
            new CompilerError("src/Foo.cs", 10, 5, "CS1002", "Semicolon expected", "error")
        };

        var result = _classifier.Classify(errors);

        Assert.Equal(ErrorClassification.Tactical, result.Classification);
        Assert.Contains("semicolon", result.SuggestedStrategy, System.StringComparison.OrdinalIgnoreCase);
        Assert.InRange(result.Confidence, 0.9f, 1f);
        Assert.Contains("src/Foo.cs", result.AffectedFiles);
    }

    [Fact]
    public void Classify_CS0246_TypeNotFound_ReturnsTactical()
    {
        var errors = new List<CompilerError>
        {
            new CompilerError("src/Bar.cs", 5, 1, "CS0246", "The type or namespace name 'Foo' could not be found", "error")
        };

        var result = _classifier.Classify(errors);

        Assert.Equal(ErrorClassification.Tactical, result.Classification);
        Assert.Contains("using", result.SuggestedStrategy, System.StringComparison.OrdinalIgnoreCase);
        Assert.InRange(result.Confidence, 0.8f, 1f);
    }

    [Fact]
    public void Classify_CS0103_NameNotFound_ReturnsTactical()
    {
        var errors = new List<CompilerError>
        {
            new CompilerError("src/Baz.cs", 15, 3, "CS0103", "The name 'x' does not exist", "error")
        };

        var result = _classifier.Classify(errors);

        Assert.Equal(ErrorClassification.Tactical, result.Classification);
        Assert.InRange(result.Confidence, 0.8f, 1f);
    }

    [Fact]
    public void Classify_CS0534_AbstractNotImplemented_ReturnsStructural()
    {
        var errors = new List<CompilerError>
        {
            new CompilerError("src/Impl.cs", 3, 14, "CS0534", "Does not implement inherited abstract member", "error")
        };

        var result = _classifier.Classify(errors);

        Assert.Equal(ErrorClassification.Structural, result.Classification);
    }

    [Fact]
    public void Classify_CS0738_InterfaceMismatch_ReturnsStructural()
    {
        var errors = new List<CompilerError>
        {
            new CompilerError("src/Service.cs", 8, 22, "CS0738", "Interface implementation mismatch", "error")
        };

        var result = _classifier.Classify(errors);

        Assert.Equal(ErrorClassification.Structural, result.Classification);
    }

    [Fact]
    public void Classify_UnknownCode_ReturnsUnknown()
    {
        var errors = new List<CompilerError>
        {
            new CompilerError("src/X.cs", 1, 1, "CS99999", "Unknown error", "error")
        };

        var result = _classifier.Classify(errors);

        Assert.Equal(ErrorClassification.Unknown, result.Classification);
        Assert.Equal(0f, result.Confidence);
    }

    [Fact]
    public void Classify_EmptyList_ReturnsUnknown()
    {
        var result = _classifier.Classify(new List<CompilerError>());

        Assert.Equal(ErrorClassification.Unknown, result.Classification);
        Assert.Equal(1f, result.Confidence);
    }

    [Fact]
    public void Classify_NullList_ReturnsUnknown()
    {
        var result = _classifier.Classify(null!);

        Assert.Equal(ErrorClassification.Unknown, result.Classification);
        Assert.Equal(1f, result.Confidence);
    }

    [Fact]
    public void Classify_MixedTacticalAndStructural_ReturnsStructural()
    {
        var errors = new List<CompilerError>
        {
            new CompilerError("src/A.cs", 1, 1, "CS1002", "Semicolon expected", "error"),
            new CompilerError("src/B.cs", 5, 1, "CS0534", "Does not implement abstract member", "error")
        };

        var result = _classifier.Classify(errors);

        Assert.Equal(ErrorClassification.Structural, result.Classification);
        Assert.Contains("src/A.cs", result.AffectedFiles);
        Assert.Contains("src/B.cs", result.AffectedFiles);
    }

    [Fact]
    public void Classify_MultipleTactical_ReturnsCombinedStrategy()
    {
        var errors = new List<CompilerError>
        {
            new CompilerError("src/A.cs", 1, 1, "CS1002", "Semicolon expected", "error"),
            new CompilerError("src/B.cs", 5, 1, "CS0246", "Type not found", "error")
        };

        var result = _classifier.Classify(errors);

        Assert.Equal(ErrorClassification.Tactical, result.Classification);
        Assert.Contains("semicolon", result.SuggestedStrategy, System.StringComparison.OrdinalIgnoreCase);
        Assert.Contains("using", result.SuggestedStrategy, System.StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Classify_CS8604_NullReference_ReturnsTactical()
    {
        var errors = new List<CompilerError>
        {
            new CompilerError("src/Null.cs", 10, 5, "CS8604", "Possible null reference argument", "error")
        };

        var result = _classifier.Classify(errors);

        Assert.Equal(ErrorClassification.Tactical, result.Classification);
        Assert.Contains("null", result.SuggestedStrategy, System.StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Classify_CS1983_AwaitWithoutAsync_ReturnsTactical()
    {
        var errors = new List<CompilerError>
        {
            new CompilerError("src/Async.cs", 3, 13, "CS1983", "await can only be used in async method", "error")
        };

        var result = _classifier.Classify(errors);

        Assert.Equal(ErrorClassification.Tactical, result.Classification);
        Assert.Contains("async", result.SuggestedStrategy, System.StringComparison.OrdinalIgnoreCase);
    }
}
