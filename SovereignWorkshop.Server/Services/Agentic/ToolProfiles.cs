using SovereignWorkshop.Core.Models.MCP;

namespace SovereignWorkshop.Server.Services.Agentic;

public static class ToolProfiles
{
    // Artificer: full workspace access for code execution
    public static readonly string[] Artificer =
    {
        ToolCategories.Search, ToolCategories.Inspect, ToolCategories.Edit, ToolCategories.Build
    };

    // Explorer: read-only workspace exploration
    public static readonly string[] Explorer =
    {
        ToolCategories.Search, ToolCategories.Inspect
    };

    // Planner: explorer + built-in tools (ask_question, explore_codebase) + task management
    public static readonly string[] Planner =
    {
        ToolCategories.Search, ToolCategories.Inspect, ToolCategories.BuiltinTerminal, ToolCategories.BuiltinChat, ToolCategories.Task
    };

    // PlannerChat: explorer + chat-safe built-in tools (explore_codebase, update_todo) + task management (no ask_question)
    public static readonly string[] PlannerChat =
    {
        ToolCategories.Search, ToolCategories.Inspect, ToolCategories.BuiltinChat, ToolCategories.Task
    };

    // Strategist default: full workspace + chat-safe built-in tools + task management (toggleable via UI)
    public static readonly string[] StrategistDefault =
    {
        ToolCategories.Search, ToolCategories.Inspect, ToolCategories.Edit, ToolCategories.Build, ToolCategories.Web, ToolCategories.BuiltinChat, ToolCategories.Task
    };
}
