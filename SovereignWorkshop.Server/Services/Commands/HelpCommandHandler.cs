using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;

namespace SovereignWorkshop.Server.Services.Commands;

public class HelpCommandHandler : ICommandHandler
{
    const int BoxWidth = 54;
    const int NameColWidth = 28;
    const int DescColWidth = BoxWidth - NameColWidth - 2;

    readonly IServiceProvider _serviceProvider;
    readonly ILogger<HelpCommandHandler> _logger;

    public string Name => "/help";
    public string Description => "Show available terminal commands.";

    public HelpCommandHandler(
        IServiceProvider serviceProvider,
        ILogger<HelpCommandHandler> logger)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
    }

    public Task<CommandResult?> ExecuteAsync(CommandContext context, CancellationToken ct = default)
    {
        // Resolve command handlers from the container at runtime, breaking the DI constructor cycle
        var handlers = _serviceProvider.GetServices<ICommandHandler>();

        var sorted = handlers
            .OrderBy(h => h.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var sb = new StringBuilder();
        sb.Append("\n");

        var border = "\u2550".Repeat(BoxWidth);

        sb.Append($"\x1b[96m╔{border}╗\n");
        sb.Append($"║\x1b[96m Available Commands ".PadRight(BoxWidth) + "\x1b[96m║\n");
        sb.Append($"╠{border}╣\n");

        foreach (var handler in sorted)
        {
            var name = handler.Name;
            var desc = handler.Description;

            sb.Append($"║\x1b[96m{name.PadRight(NameColWidth)}\x1b[37m");
            sb.Append(WrapDescription(desc, DescColWidth));
        }

        sb.Append($"\x1b[96m╚{border}╝\n");
        sb.Append("\x1b[0m\n");

        return Task.FromResult<CommandResult?>(new CommandResult(true, null, sb.ToString(), null));
    }

    string WrapDescription(string desc, int maxWidth)
    {
        if (desc.Length <= maxWidth)
        {
            return desc.PadRight(maxWidth) + "║\n";
        }

        var sb = new StringBuilder();
        var words = desc.Split(' ');
        var line = "";

        foreach (var word in words)
        {
            var test = string.IsNullOrEmpty(line) ? word : line + " " + word;
            if (test.Length > maxWidth)
            {
                sb.Append(line.PadRight(maxWidth) + "║\n");
                sb.Append("║" + " ".PadRight(NameColWidth));
                line = word;
            }
            else
            {
                line = test;
            }
        }

        if (!string.IsNullOrEmpty(line))
        {
            sb.Append(line.PadRight(maxWidth) + "║\n");
        }

        return sb.ToString();
    }
}

static class StringExtensions
{
    public static string Repeat(this string s, int count)
    {
        if (s.Length == 1)
            return new string(s[0], count);

        var sb = new StringBuilder();
        for (int i = 0; i < count; i++) sb.Append(s);
        return sb.ToString();
    }
}
