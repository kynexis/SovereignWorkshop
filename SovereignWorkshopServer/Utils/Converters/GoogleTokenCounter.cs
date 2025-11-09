using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Linq;
using Mscc.GenerativeAI;

namespace SovereignWorkshopServer.Utils.Converters;

public static class GoogleTokenCounter
{
    private static readonly ConcurrentDictionary<string, int> _tokenCountCache = new();

    public static async Task<int> CountTokensAsync(GenerativeModel client, GenerateContentRequest request, CancellationToken cancellationToken = default)
    {
        if (client == null) throw new ArgumentNullException(nameof(client));
        if (request?.Contents == null || !request.Contents.Any())
        {
            return 0;
        }

        var cacheKey = GenerateCacheKey(request, client.Model);

        if (_tokenCountCache.TryGetValue(cacheKey, out var cachedCount))
        {
            return cachedCount;
        }

        // The CountTokens endpoint only considers the contents, not the generation config or tools.
        var countRequest = new GenerateContentRequest { Contents = request.Contents };

        var tokenResult = await client.CountTokens(countRequest, null, cancellationToken).ConfigureAwait(false);
        if (tokenResult == null)
        {
            throw new InvalidOperationException("CountTokens returned null token result.");
        }

        var total = tokenResult.TotalTokens;
        _tokenCountCache.TryAdd(cacheKey, total);
        return total;
    }

    private static string GenerateCacheKey(GenerateContentRequest request, string modelId)
    {
        var sb = new StringBuilder();
        var config = request.GenerationConfig;

        sb.Append("model=").Append(modelId).Append('|');
        if (config?.Temperature is { } t) sb.Append("temp=").Append(t.ToString("G")).Append('|');
        if (config?.TopP is { } tp) sb.Append("topP=").Append(tp.ToString("G")).Append('|');
        if (config?.TopK is { } tk) sb.Append("topK=").Append(tk).Append('|');
        if (config?.Seed is { } sd) sb.Append("seed=").Append(sd).Append('|');
        if (config?.MaxOutputTokens is { } mo) sb.Append("maxout=").Append(mo).Append('|');

        foreach (var content in request.Contents)
        {
            var role = content.Role ?? "user";
            var textParts = (content.Parts ?? Enumerable.Empty<IPart>()).OfType<TextData>().Select(td => td.Text ?? string.Empty);
            var text = string.Join("\n", textParts);
            sb.Append("msg[").Append(role).Append("]=").Append(text.Replace("\r\n", "\n")).Append("||");
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash);
    }

    public static void ClearCache() => _tokenCountCache.Clear();
}
