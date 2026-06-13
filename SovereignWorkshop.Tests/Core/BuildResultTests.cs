using SovereignWorkshop.Core.Domain;
using Xunit;

namespace SovereignWorkshop.Tests.Core;

public class CompilerOutputParserTests
{
    [Fact]
    public void Parse_SingleError_ReturnsBuildFailure()
    {
        var output = "src/Foo.cs(10,5): error CS0103: The name 'x' does not exist in the current context";
        var result = CompilerOutputParser.Parse(output, string.Empty, 100);

        Assert.False(result.Success);
        Assert.Single(result.Errors);
        Assert.Equal("src/Foo.cs", result.Errors[0].FilePath);
        Assert.Equal(10, result.Errors[0].Line);
        Assert.Equal(5, result.Errors[0].Column);
        Assert.Equal("CS0103", result.Errors[0].ErrorCode);
        Assert.Equal("The name 'x' does not exist in the current context", result.Errors[0].Message);
        Assert.Equal("error", result.Errors[0].Severity);
        Assert.Empty(result.Warnings);
        Assert.Equal(100, result.DurationMs);
    }

    [Fact]
    public void Parse_SingleWarning_ReturnsBuildSuccess()
    {
        var output = "src/Foo.cs(20,3): warning CS0168: The variable 'y' is declared but never used";
        var result = CompilerOutputParser.Parse(output, string.Empty, 50);

        Assert.True(result.Success);
        Assert.Empty(result.Errors);
        Assert.Single(result.Warnings);
        Assert.Equal("CS0168", result.Warnings[0].ErrorCode);
    }

    [Fact]
    public void Parse_MixedErrorsAndWarnings_SeparatesCorrectly()
    {
        var output =
            "src/A.cs(1,1): error CS0103: name missing\n" +
            "src/B.cs(5,2): warning CS0168: unused var\n" +
            "src/C.cs(10,3): error CS0246: type not found";

        var result = CompilerOutputParser.Parse(output, string.Empty, 200);

        Assert.False(result.Success);
        Assert.Equal(2, result.Errors.Count);
        Assert.Single(result.Warnings);
        Assert.Equal("CS0103", result.Errors[0].ErrorCode);
        Assert.Equal("CS0246", result.Errors[1].ErrorCode);
        Assert.Equal("CS0168", result.Warnings[0].ErrorCode);
    }

    [Fact]
    public void Parse_StderrOutput_IsIncluded()
    {
        var result = CompilerOutputParser.Parse(string.Empty, "src/D.cs(7,4): error CS0165: use of unassigned variable", 80);

        Assert.False(result.Success);
        Assert.Single(result.Errors);
        Assert.Equal("CS0165", result.Errors[0].ErrorCode);
    }

    [Fact]
    public void Parse_NoErrors_NoWarnings_ReturnsSuccess()
    {
        var output = "Build succeeded.\n0 Warning(s)\n0 Error(s)\n\nTime Elapsed 00:00:01.23";
        var result = CompilerOutputParser.Parse(output, string.Empty, 1230);

        Assert.True(result.Success);
        Assert.Empty(result.Errors);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void Parse_NullStdout_DoesNotThrow()
    {
        var result = CompilerOutputParser.Parse(null!, string.Empty, 10);

        Assert.True(result.Success);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Parse_NullStderr_DoesNotThrow()
    {
        var result = CompilerOutputParser.Parse("some output", null!, 10);

        Assert.True(result.Success);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Parse_EmptyStrings_ReturnsSuccess()
    {
        var result = CompilerOutputParser.Parse(string.Empty, string.Empty, 0);

        Assert.True(result.Success);
        Assert.Empty(result.Errors);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public void GetSignature_ReturnsSeverityCodeMessage()
    {
        var error = new CompilerError("src/Foo.cs", 10, 5, "CS0103", "The name 'x' does not exist", "error");

        var signature = error.GetSignature();

        Assert.Equal("error:CS0103:The name 'x' does not exist", signature);
    }

    [Fact]
    public void GetSignature_IgnoresFilePathLineColumn()
    {
        var error1 = new CompilerError("src/Foo.cs", 10, 5, "CS0103", "The name 'x' does not exist", "error");
        var error2 = new CompilerError("src/Bar.cs", 99, 1, "CS0103", "The name 'x' does not exist", "error");

        Assert.Equal(error1.GetSignature(), error2.GetSignature());
    }

    [Fact]
    public void Parse_IgnoresNonErrorLines()
    {
        var output =
            "  Determining projects to restore...\n" +
            "  All projects are up-to-date for restore.\n" +
            "  MyProject -> bin/Debug/net8.0/MyProject.dll\n" +
            "src/Foo.cs(3,1): error CS0168: unused variable\n" +
            "Build FAILED.\n" +
            "1 Error(s)";

        var result = CompilerOutputParser.Parse(output, string.Empty, 150);

        Assert.False(result.Success);
        Assert.Single(result.Errors);
        Assert.Equal("CS0168", result.Errors[0].ErrorCode);
    }

    [Fact]
    public void Parse_RawOutput_ContainsCombinedOutput()
    {
        var stdout = "Build output";
        var stderr = "Error output";
        var result = CompilerOutputParser.Parse(stdout, stderr, 10);

        Assert.Contains("Build output", result.RawOutput);
        Assert.Contains("Error output", result.RawOutput);
    }
}
