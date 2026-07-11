// C#
using System;
using System.Collections;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Mscc.GenerativeAI;
using SovereignWorkshop.Adapters.Interfaces;

namespace SovereignWorkshop.Adapters.Helpers
{
    public class TokenCountingClient : ITokenCountingClient
    {
        private readonly ILogger<TokenCountingClient> _logger;

        public TokenCountingClient(ILogger<TokenCountingClient> logger)
        {
            _logger = logger;
        }

        public Task<int> CountTokensAsync(GenerateContentRequest request, CancellationToken cancellationToken = default)
        {
            try
            {
                if (request is null)
                {
                    _logger.LogDebug("CountTokensAsync called with null request.");
                    return Task.FromResult(0);
                }

                // 1) If the SDK provides a direct helper method, call it here.
                // (Uncomment and use if Mscc.GenerativeAI exposes a token counting helper.)
                // try { var sdkCount = MsccTokenHelper.Count(request); return Task.FromResult(sdkCount); } catch { /* ignore and continue */ }

                // 2) Try to extract human-readable text content from commonly-used properties
                // Use reflection so this implementation remains compatible if the vendor request shape changes.
                var extracted = ExtractTextFromRequest(request);
                if (string.IsNullOrWhiteSpace(extracted))
                {
                    _logger.LogDebug("No textual content found on GenerateContentRequest; returning 0 tokens.");
                    return Task.FromResult(0);
                }

                // 3) Conservative approximation: count whitespace-separated words as tokens.
                // This is not exact for vendor tokenization but is a safe fallback.
                var count = ApproximateTokenCount(extracted);
                return Task.FromResult(count);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Token counting failed - returning 0");
                return Task.FromResult(0);
            }
        }

        private static int ApproximateTokenCount(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return 0;
            // Simple word split - conservative approx.
            var tokens = text.Split(default(char[]), StringSplitOptions.RemoveEmptyEntries);
            return tokens.Length;
        }

        private static string ExtractTextFromRequest(GenerateContentRequest request)
        {
            // Attempt several possibilities in order - adapt if you know the exact request shape.
            var sb = new StringBuilder();

            var type = request.GetType();

            // 1) "Contents" property: often a collection of content items (e.g., text blocks)
            var contentsProp = type.GetProperty("Contents");
            if (contentsProp?.GetValue(request) is IEnumerable contents)
            {
                foreach (var item in contents)
                {
                    if (item is null) continue;

                    // Try common properties on the content item (Text, Content, Value)
                    var itemType = item.GetType();
                    var textProp = itemType.GetProperty("Text") ?? itemType.GetProperty("Content") ?? itemType.GetProperty("Value");
                    if (textProp?.GetValue(item) is string s && !string.IsNullOrEmpty(s))
                    {
                        sb.AppendLine(s);
                        continue;
                    }

                    // fallback to ToString()
                    var toStr = item.ToString();
                    if (!string.IsNullOrWhiteSpace(toStr))
                    {
                        sb.AppendLine(toStr);
                    }
                }

                if (sb.Length > 0) return sb.ToString();
            }

            // 2) "CachedContent" or "Cached" property (string or collection)
            var cachedProp = type.GetProperty("CachedContent") ?? type.GetProperty("Cached");
            if (cachedProp?.GetValue(request) is string cachedStr && !string.IsNullOrWhiteSpace(cachedStr))
            {
                sb.AppendLine(cachedStr);
                return sb.ToString();
            }

            if (cachedProp?.GetValue(request) is IEnumerable cachedEnum)
            {
                foreach (var item in cachedEnum)
                {
                    if (item == null) continue;
                    var s = item.ToString();
                    if (!string.IsNullOrWhiteSpace(s)) sb.AppendLine(s);
                }

                if (sb.Length > 0) return sb.ToString();
            }

            // 3) "Model" is usually a model name, not content. Avoid using Model for token count.

            // 4) Try common single-string properties like "Text", "Prompt", "Input"
            var fallbackNames = new[] { "Text", "Prompt", "Input", "Message", "Body" };
            foreach (var name in fallbackNames)
            {
                var p = type.GetProperty(name);
                if (p?.GetValue(request) is string val && !string.IsNullOrWhiteSpace(val))
                {
                    sb.AppendLine(val);
                    return sb.ToString();
                }
            }

            // 5) As a last resort, use ToString()
            var fallback = request.ToString();
            if (!string.IsNullOrWhiteSpace(fallback))
            {
                sb.AppendLine(fallback);
                return sb.ToString();
            }

            return string.Empty;
        }
    }
}