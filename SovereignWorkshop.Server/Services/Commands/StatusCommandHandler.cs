using System.Text;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Domain;
using SovereignWorkshop.Core.Interfaces;

namespace SovereignWorkshop.Server.Services.Commands;

public class StatusCommandHandler : ICommandHandler
{
    const int BoxWidth = 60;

    readonly ILogger<StatusCommandHandler> _logger;

    public string Name => "/status";
    public string Description => "Show active blueprint milestone progress.";

    public StatusCommandHandler(ILogger<StatusCommandHandler> logger)
    {
        _logger = logger;
    }

    public Task<CommandResult?> ExecuteAsync(CommandContext context, CancellationToken ct = default)
    {
        var blueprint = context.Blueprint;
        if (blueprint == null)
        {
            return Task.FromResult<CommandResult?>(new CommandResult(false, "No active blueprint found.", null, null));
        }

        var sb = new StringBuilder();
        sb.Append("\n");

        var border = "\u2550".Repeat(BoxWidth);

        /* ── Header ── */
        sb.Append($"\x1b[96m╔{border}╗\n");
        sb.Append($"║\x1b[96m Blueprint Status\x1b[0m".PadRight(BoxWidth) + "║\n");
        sb.Append($"╠{border}╣\n");

        sb.Append($"║\x1b[37m Objective:\x1b[96m{Truncate(blueprint.MasterObjective, BoxWidth - 13).PadRight(BoxWidth)}║\n");
        sb.Append($"║\x1b[37m Grounded:\x1b[96m{(blueprint.IsGrounded ? "\x1b[32mYes\x1b[96m" : "\x1b[31mNo\x1b[96m")}".PadRight(BoxWidth) + "║\n");
        sb.Append($"╠{border}╣\n");

        /* ── Milestones ── */
        sb.Append($"║\x1b[96m Milestones\x1b[0m".PadRight(BoxWidth) + "║\n");
        sb.Append($"╠{border}╣\n");

        if (blueprint.Milestones.Count == 0)
        {
            sb.Append($"║\x1b[37m  (none)\x1b[0m".PadRight(BoxWidth) + "║\n");
        }
        else
        {
            foreach (var ms in blueprint.Milestones)
            {
                var marker = GetStatusMarker(ms.Status);
                var line = $"  {marker} [{ms.Order}] {ms.Description} ({ms.Steps.Count} steps)";
                sb.Append($"║\x1b[37m{Truncate(line, BoxWidth - 1).PadRight(BoxWidth)}║\n");
            }
        }

        sb.Append($"╠{border}╣\n");

        /* ── Footer ── */
        int completed = blueprint.Milestones.Count(m => m.Status == MilestoneStatus.Completed);
        int failed = blueprint.Milestones.Count(m => m.Status == MilestoneStatus.Failed);
        int active = blueprint.Milestones.Count(m => m.Status == MilestoneStatus.Active);
        int pending = blueprint.Milestones.Count(m => m.Status == MilestoneStatus.Pending);

        sb.Append($"║\x1b[37m  Progress: \x1b[32m{completed}\x1b[37m ✔ \x1b[33m{active}\x1b[37m ▶ \x1b[31m{failed}\x1b[37m ✘ \x1b[90m{pending}\x1b[37m ◌\x1b[0m".PadRight(BoxWidth) + "║\n");

        if (blueprint.IdentifiedBlockers.Count > 0)
        {
            sb.Append($"║\x1b[37m  Blockers: \x1b[31m{blueprint.IdentifiedBlockers.Count}\x1b[0m".PadRight(BoxWidth) + "║\n");
        }

        if (blueprint.DirtyFiles.Count > 0)
        {
            sb.Append($"║\x1b[37m  Dirty files: \x1b[33m{blueprint.DirtyFiles.Count}\x1b[0m".PadRight(BoxWidth) + "║\n");
        }

        sb.Append($"\x1b[96m╚{border}╝\n");
        sb.Append("\x1b[0m\n");

        return Task.FromResult<CommandResult?>(new CommandResult(true, null, sb.ToString(), null));
    }

    static string GetStatusMarker(MilestoneStatus status) => status switch
    {
        MilestoneStatus.Completed => "\x1b[32m✔\x1b[0m",
        MilestoneStatus.Active => "\x1b[33m▶\x1b[0m",
        MilestoneStatus.Failed => "\x1b[31m✘\x1b[0m",
        MilestoneStatus.Blocked => "\x1b[35m⚠\x1b[0m",
        _ => "\x1b[90m◌\x1b[0m"
    };

    static string Truncate(string value, int maxWidth)
    {
        if (value.Length <= maxWidth) return value;
        return value[..(maxWidth - 3)] + "...";
    }
}
