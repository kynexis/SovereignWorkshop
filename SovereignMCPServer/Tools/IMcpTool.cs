namespace SovereignMCPServer.Tools;

public interface IMcpTool
{
    string Name { get; }
    string Description { get; }
    string Category { get; }
    Type ArgType { get; } // The Type of the argument class/record
    Task<object> ExecuteAsync(object args);
}