namespace SovereignWorkshop.Core.Models.MCP;

public static class ToolCategories
{
    public const string Search = "search";
    public const string Inspect = "inspect";
    public const string Edit = "edit";
    public const string Build = "build";
    public const string BuiltinTerminal = "builtin_terminal";
    public const string BuiltinChat = "builtin_chat";
    public const string Web = "web";
    public const string Git = "git";
    public const string Task = "task";

    public static readonly string[] Workspace = { Search, Inspect, Edit, Build, Git };
    public static readonly string[] ReadWrite = { Search, Inspect };
}
