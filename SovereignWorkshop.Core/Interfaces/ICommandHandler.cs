using System.Threading;
using System.Threading.Tasks;

namespace SovereignWorkshop.Core.Interfaces;

public interface ICommandHandler
{
    string Name { get; }
    string Description { get; }
    Task<CommandResult?> ExecuteAsync(CommandContext context, CancellationToken ct = default);
}
