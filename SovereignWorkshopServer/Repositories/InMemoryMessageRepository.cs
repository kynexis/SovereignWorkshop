using System.Collections.Concurrent;
using SovereignWorkshopServer.Models;

namespace SovereignWorkshopServer.Repositories;

public class InMemoryMessageRepository : IMessageRepository
{
    // store by id
    private readonly ConcurrentDictionary<Guid, GhostChatMessageDto> _store = new();
    // maintain insertion order in a thread-safe list
    private readonly ConcurrentQueue<Guid> _order = new();

    public Task<GhostChatMessageDto> CreateAsync(GhostChatMessageDto message)
    {
        var id = message.Id == Guid.Empty ? Guid.NewGuid() : message.Id;
        var dto = message with { Id = id, CreatedUtc = message.CreatedUtc == default ? DateTime.UtcNow : message.CreatedUtc };
        if (_store.TryAdd(dto.Id, dto))
        {
            _order.Enqueue(dto.Id);
        }
        else
        {
            _store[dto.Id] = dto;
        }
        return Task.FromResult(dto);
    }

    public Task<IEnumerable<GhostChatMessageDto>> ListAsync(int skip = 0, int take = 100)
    {
        var ids = _order.ToArray()
            .Skip(skip)
            .Take(take)
            .ToArray();

        var items = ids.Select(id => _store.TryGetValue(id, out var v) ? v : null)
                       .Where(x => x != null)!
                       .ToList();
        return Task.FromResult<IEnumerable<GhostChatMessageDto>>(items);
    }

    public Task<GhostChatMessageDto?> GetByIdAsync(Guid id)
    {
        return Task.FromResult(_store.TryGetValue(id, out var v) ? v : null);
    }

    public Task<bool> UpdateAsync(GhostChatMessageDto message)
    {
        if (message == null || message.Id == Guid.Empty) return Task.FromResult(false);
        if (!_store.ContainsKey(message.Id)) return Task.FromResult(false);
        var updated = message with { UpdatedUtc = DateTime.UtcNow };
        _store[message.Id] = updated;
        return Task.FromResult(true);
    }

    public Task<bool> DeleteAsync(Guid id)
    {
        var removed = _store.TryRemove(id, out _);
        if (removed)
        {
            // remove from queue by rebuilding (cheap for dev); replace with better structure if needed
            var remaining = _order.ToArray().Where(x => x != id).ToArray();
            while (_order.TryDequeue(out _)) { }
            foreach (var rid in remaining) _order.Enqueue(rid);
        }
        return Task.FromResult(removed);
    }

    public Task<int> CountAsync() => Task.FromResult(_store.Count);
}
