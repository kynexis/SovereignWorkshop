using System.Threading;
using System.Threading.Tasks;

namespace SovereignWorkshop.Core.Interfaces;

public interface ICommandRouter
{
    Task<CommandResult?> TryExecuteAsync(string rawInput, CommandContext context, CancellationToken ct = default);

    IReadOnlyList<string> GetCommandNames();
}
