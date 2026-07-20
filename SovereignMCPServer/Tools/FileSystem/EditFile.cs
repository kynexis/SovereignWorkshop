using System.Text;
using SovereignMCPServer.Models;
using SovereignMCPServer.Services;

namespace SovereignMCPServer.Tools.FileSystem;

public class EditFile : IMcpTool
{
    readonly string _workspaceRoot;

    public EditFile(string workspaceRoot)
    {
        _workspaceRoot = workspaceRoot;
    }

    public string Name => "edit_file";

    public string Description =>
        @"Replace exact text in one file. The oldString must match exactly, including whitespace and indentation. Set replaceAll to true to replace all occurrences.";

    public string Category => "edit";

    public Type ArgType => typeof(EditFileArgs);

    public async Task<object> ExecuteAsync(object args)
    {
        var editArgs = args as EditFileArgs
            ?? throw new InvalidOperationException("Invalid args type");

        if (string.IsNullOrEmpty(editArgs.OldString))
            return new ToolResponse { Error = "oldString must not be empty. Use write to create or overwrite a file." };

        if (editArgs.OldString == editArgs.NewString)
            return new ToolResponse { Error = "No changes to apply: oldString and newString are identical." };

        try
        {
            string fullPath = Path.IsPathRooted(editArgs.Path!)
                ? Path.GetFullPath(editArgs.Path!)
                : Path.GetFullPath(Path.Combine(_workspaceRoot, editArgs.Path!));

            if (!McpToolManager.IsWithinWorkspace(fullPath, _workspaceRoot))
                return new ToolResponse { Error = $"Path is outside workspace root: {_workspaceRoot}" };

            if (!File.Exists(fullPath))
                return new ToolResponse { Error = $"File not found: {fullPath}" };

            byte[] fileBytes = await File.ReadAllBytesAsync(fullPath);

            // Decode with BOM handling
            bool hasBom = fileBytes.Length >= 3
                && fileBytes[0] == 0xEF
                && fileBytes[1] == 0xBB
                && fileBytes[2] == 0xBF;

            string content = Encoding.UTF8.GetString(
                hasBom ? fileBytes.AsSpan(3) : fileBytes);

            // Detect file line ending
            string lineEnding = content.Contains("\r\n") ? "\r\n" : "\n";

            // Normalize inputs to match file line endings
            string oldStr = NormalizeLineEndings(editArgs.OldString!, lineEnding);
            string newStr = NormalizeLineEndings(editArgs.NewString!, lineEnding);

            // Count all occurrences
            int count = CountOccurrences(content, oldStr);

            if (count == 0)
                return new ToolResponse
                {
                    Error = "Could not find oldString in the file. It must match exactly, including whitespace and indentation."
                };

            if (count > 1 && editArgs.ReplaceAll != true)
                return new ToolResponse
                {
                    Error = "Found multiple exact matches for oldString. Provide more surrounding context or set replaceAll to true."
                };

            // Calculate line range of the edit
            int firstIndex = content.IndexOf(oldStr, StringComparison.Ordinal);
            int startLine = CountNewlines(content, firstIndex) + 1;
            int linesInMatch = CountNewlines(oldStr, oldStr.Length) + 1;

            int endLine;
            if (editArgs.ReplaceAll == true && count > 1)
            {
                int lastIndex = content.LastIndexOf(oldStr, StringComparison.Ordinal);
                endLine = CountNewlines(content, lastIndex) + 1 + linesInMatch - 1;
            }
            else
            {
                endLine = startLine + linesInMatch - 1;
            }

            string replaced = editArgs.ReplaceAll == true
                ? content.Replace(oldStr, newStr)
                : ReplaceFirst(content, oldStr, newStr);

            // Write back preserving BOM
            byte[] newBytes;
            using (var ms = new MemoryStream())
            {
                if (hasBom)
                    ms.Write(new byte[] { 0xEF, 0xBB, 0xBF });

                byte[] textBytes = Encoding.UTF8.GetBytes(replaced);
                ms.Write(textBytes);
                newBytes = ms.ToArray();
            }

            await File.WriteAllBytesAsync(fullPath, newBytes);

            return new ToolResponse
            {
                Result = new EditFileResult(
                    Path: fullPath,
                    StartLine: startLine,
                    EndLine: endLine,
                    Replacements: count
                )
            };
        }
        catch (Exception ex)
        {
            return new ToolResponse { Error = $"Error editing file: {ex.Message}" };
        }
    }

    static string NormalizeLineEndings(string text, string targetEnding)
    {
        if (targetEnding == "\n")
            return text.Replace("\r\n", "\n").Replace("\r", "\n");

        return text.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n");
    }

    static string ReplaceFirst(string content, string oldStr, string newStr)
    {
        int index = content.IndexOf(oldStr, StringComparison.Ordinal);
        return content[..index] + newStr + content[(index + oldStr.Length)..];
    }

    static int CountOccurrences(string content, string search)
    {
        int count = 0;
        int index = 0;
        while ((index = content.IndexOf(search, index, StringComparison.Ordinal)) != -1)
        {
            count++;
            index += search.Length;
        }
        return count;
    }

    static int CountNewlines(string text, int upToIndex)
    {
        int count = 0;
        for (int i = 0; i < upToIndex && i < text.Length; i++)
        {
            if (text[i] == '\n') count++;
        }
        return count;
    }
}
