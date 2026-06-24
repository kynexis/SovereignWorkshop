namespace SovereignWorkshop.Core.Models.MCP;

public static class ToolCategories
{
    public const string Search = "search";
    public const string Inspect = "inspect";
    public const string Edit = "edit";
    public const string Build = "build";
    public const string Builtin = "builtin";
    public const string Web = "web";
    public const string GitHub = "github";

    public static readonly string[] Workspace = { Search, Inspect, Edit, Build };
    public static readonly string[] ReadWrite = { Search, Inspect };
}
