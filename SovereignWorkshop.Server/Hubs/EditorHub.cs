using Microsoft.AspNetCore.SignalR;

namespace SovereignWorkshop.Server.Hubs;

public class EditorHub : Hub
{
    public Task BroadcastFileChanged(string path)
    {
        return Clients.All.SendAsync("FileChanged", path);
    }

    public Task BroadcastFileDeleted(string path)
    {
        return Clients.All.SendAsync("FileDeleted", path);
    }

    public Task BroadcastFileRenamed(string oldPath, string newPath)
    {
        return Clients.All.SendAsync("FileRenamed", oldPath, newPath);
    }
}
