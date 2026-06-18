using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using SovereignWorkshop.Core.Interfaces;

namespace SovereignWorkshop.Server.Services.Commands;

public class CacheCommandHandler : ICommandHandler
{
    private readonly IHttpClientFactory _httpFactory;
    private readonly IConfiguration _config;
    private readonly ILogger<CacheCommandHandler> _logger;

    public string Name => "/cache";
    public string Description => "Display llama-server token usage and KV cache diagnostics.";

    public CacheCommandHandler(
        IHttpClientFactory httpFactory,
        IConfiguration config,
        ILogger<CacheCommandHandler> logger)
    {
        _httpFactory = httpFactory;
        _config = config;
        _logger = logger;
    }

    public async Task<CommandResult?> ExecuteAsync(CommandContext context, CancellationToken ct = default)
    {
        var client = _httpFactory.CreateClient("LlamaServer.Local");

        if (client?.BaseAddress == null)
        {
            return new CommandResult(
                false,
                "LlamaServer.Local client is not configured. Ensure LlamaServer:Local:Endpoint is set.",
                null, null);
        }

        string? predictedTotal = null;
        string? evaluatedTotal = null;
        string? tokensPerSecond = null;
        string? kvUsageRatio = null;
        string? kvTokensTotal = null;

        try
        {
            var response = await client.GetAsync("/metrics", ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            predictedTotal = ExtractMetric(body, "tokens_predicted_total");
            evaluatedTotal = ExtractMetric(body, "tokens_evaluated_total");
            tokensPerSecond = ExtractMetric(body, "predicted_tokens_seconds");
            kvUsageRatio = ExtractMetric(body, "kv_cache_usage_ratio");
            kvTokensTotal = ExtractMetric(body, "kv_cache_tokens_total");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fetch metrics from llama-server at {Url}", client.BaseAddress);
            return new CommandResult(
                false,
                $"Cannot reach llama-server metrics at {client.BaseAddress}: {ex.Message}",
                null, null);
        }

        var output = FormatOutput(predictedTotal, evaluatedTotal, tokensPerSecond, kvUsageRatio, kvTokensTotal);

        return new CommandResult(true, null, output, null);
    }

    string ExtractMetric(string body, string metricName)
    {
        var pattern = $"^llamacpp[:_]{Regex.Escape(metricName)}(?:\\{{[^}}]*\\}})?\\s+([\\d.]+)";
        var match = Regex.Match(body, pattern, RegexOptions.Multiline);
        return match.Success ? match.Groups[1].Value : "N/A";
    }

    string FormatOutput(
        string predictedTotal,
        string evaluatedTotal,
        string tokensPerSecond,
        string kvUsageRatio,
        string kvTokensTotal)
    {
        var sb = new StringBuilder();

        sb.Append("\n");

        /* ── Token Usage ── */
        sb.Append("\x1b[96m");
        sb.Append("╔══ Token Usage ═══════════════════════════════════════╗\n");

        var genLabel = "  Generated tokens:  ";
        var promptLabel = "  Prompt tokens:     ";
        var speedLabel = "  Generation speed:  ";

        var genValue = FormatValue(predictedTotal, true);
        var promptValue = FormatValue(evaluatedTotal, true);
        var speedValue = FormatSpeed(tokensPerSecond);

        sb.Append($"║{genLabel}\x1b[37m{genValue.PadRight(25)}║\n");
        sb.Append($"║{promptLabel}\x1b[37m{promptValue.PadRight(25)}║\n");
        sb.Append($"║{speedLabel}\x1b[37m{speedValue.PadRight(25)}║\n");

        sb.Append("\x1b[96m╠══════════════════════════════════════════════════════╣\n");

        /* ── KV Cache ── */
        sb.Append("╔══ KV Cache (Active Memory) ═════════════════════════╗\n");

        var usageLabel = "  Cache usage:       ";
        var tokensLabel = "  Cache tokens:      ";

        var usageValue = FormatRatio(kvUsageRatio);
        var tokensValue = FormatValue(kvTokensTotal, true);

        sb.Append($"║{usageLabel}\x1b[37m{usageValue.PadRight(25)}║\n");
        sb.Append($"║{tokensLabel}\x1b[37m{tokensValue.PadRight(25)}║\n");

        sb.Append("\x1b[96m╚══════════════════════════════════════════════════════╝\n");
        sb.Append("\x1b[0m\n");

        return sb.ToString();
    }

    string FormatValue(string value, bool isInteger)
    {
        if (value == "N/A") return "N/A";

        if (isInteger)
        {
            if (double.TryParse(value, out var num))
            {
                return ((long)num).ToString();
            }
        }

        return value;
    }

    string FormatSpeed(string value)
    {
        if (value == "N/A") return "N/A";

        if (double.TryParse(value, out var num))
        {
            return $"{num:F1} tok/s";
        }

        return value;
    }

    string FormatRatio(string value)
    {
        if (value == "N/A") return "N/A";

        if (double.TryParse(value, out var num))
        {
            return $"{num * 100:F1}%";
        }

        return value;
    }
}
