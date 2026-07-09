using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SovereignMCPServer.Models;

namespace SovereignMCPServer.Clients;

public class SovereignServerClient
{
    private readonly HttpClient _http;
    private readonly ILogger _logger;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public SovereignServerClient(string serverUrl, ILogger logger)
    {
        _logger = logger;
        _http = new HttpClient
        {
            BaseAddress = new Uri(serverUrl.TrimEnd('/')),
            Timeout = TimeSpan.FromSeconds(15)
        };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json");
    }

    public async Task<List<TaskResult>> ListTasksAsync(
        string? project,
        string? status,
        bool includeAbandoned,
        CancellationToken ct = default)
    {
        var query = new List<string>();
        if (!string.IsNullOrWhiteSpace(project))
            query.Add($"project={Uri.EscapeDataString(project)}");
        if (!string.IsNullOrWhiteSpace(status))
            query.Add($"status={Uri.EscapeDataString(status)}");
        query.Add($"includeAbandoned={includeAbandoned}");

        var url = $"/api/tasks?{string.Join("&", query)}";
        var response = await _http.GetAsync(url, ct);

        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException($"List tasks failed: {response.StatusCode} - {body}");
        }

        var json = await response.Content.ReadAsStringAsync(ct);
        return JsonSerializer.Deserialize<List<TaskResult>>(json, JsonOptions)
            ?? new List<TaskResult>();
    }

    public async Task<TaskResult> GetTaskAsync(string id, CancellationToken ct = default)
    {
        var response = await _http.GetAsync($"/api/tasks/{id}", ct);

        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException($"Get task failed: {response.StatusCode} - {body}");
        }

        var json = await response.Content.ReadAsStringAsync(ct);
        return JsonSerializer.Deserialize<TaskResult>(json, JsonOptions)
            ?? throw new InvalidOperationException("Task deserialized to null");
    }

    public async Task<TaskResult> CreateTaskAsync(
        string title,
        string? project,
        string? description,
        string? status,
        string? priority,
        string[]? labels,
        string? assignee,
        CancellationToken ct = default)
    {
        var payload = new
        {
            ProjectName = project,
            Title = title,
            Description = description,
            Status = status,
            Priority = priority,
            Labels = labels,
            Assignee = assignee
        };

        var response = await _http.PostAsJsonAsync("/api/tasks", payload, ct);

        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException($"Create task failed: {response.StatusCode} - {body}");
        }

        var json = await response.Content.ReadAsStringAsync(ct);
        return JsonSerializer.Deserialize<TaskResult>(json, JsonOptions)
            ?? throw new InvalidOperationException("Created task deserialized to null");
    }

    public async Task<TaskResult> UpdateTaskAsync(
        string id,
        string? title,
        string? description,
        string? status,
        string? priority,
        string[]? labels,
        string? assignee,
        string? project,
        CancellationToken ct = default)
    {
        var payload = new
        {
            Title = title,
            Description = description,
            Status = status,
            Priority = priority,
            Labels = labels,
            Assignee = assignee,
            ProjectName = project
        };

        var json = JsonSerializer.Serialize(payload);
        var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");

        var response = await _http.PatchAsync($"/api/tasks/{id}", content, ct);

        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException($"Update task failed: {response.StatusCode} - {body}");
        }

        // PATCH returns 204 NoContent, so fetch the updated task
        return await GetTaskAsync(id, ct);
    }

    public void Dispose()
    {
        _http.Dispose();
    }
}
