using System.Text;
using System.Text.Json.Serialization;
using HtmlAgilityPack;
using SovereignMCPServer.Models;
using SovereignMCPServer.Tools;
namespace SovereignMCPServer.Tools.Web;

public record ContentBrowseArgs(
    [property: JsonPropertyName("url")] string Url
);

public class ContentBrowseTool : IMcpTool
{
    public string Name => "web_browse";
    public string Description => "Fetches the main textual content from a URL, stripping HTML tags.";
    public Type ArgType => typeof(ContentBrowseArgs);

    private readonly HttpClient _httpClient;

    public ContentBrowseTool()
    {
        _httpClient = new HttpClient();
        // Set a reasonable User-Agent
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/58.0.3029.110 Safari/537.36");
    }

    public async Task<object> ExecuteAsync(object args)
    {
        var toolArgs = (ContentBrowseArgs)args;
        
        if (!Uri.TryCreate(toolArgs.Url, UriKind.Absolute, out var uri))
        {
            return new ToolResponse(Error: $"Invalid URL format: '{toolArgs.Url}'");
        }

        try
        {
            var response = await _httpClient.GetAsync(uri);
            if (!response.IsSuccessStatusCode)
            {
                return new ToolResponse(Error: $"Failed to fetch URL. Status code: {response.StatusCode}");
            }

            var html = await response.Content.ReadAsStringAsync();
            var doc = new HtmlDocument();
            doc.LoadHtml(html);

            var textNodes = doc.DocumentNode.SelectNodes("//body//text()[normalize-space()]");
            
            if (textNodes == null || !textNodes.Any())
            {
                return new ToolResponse(Result: string.Empty);
            }

            var sb = new StringBuilder();
            foreach (var node in textNodes)
            {
                sb.AppendLine(HtmlEntity.DeEntitize(node.InnerText).Trim());
            }

            // A simple way to reduce excessive whitespace
            var cleanText = System.Text.RegularExpressions.Regex.Replace(sb.ToString(), @"(\s*\n\s*){3,}", "\n\n");

            return new ToolResponse(Result: cleanText);
        }
        catch (HttpRequestException ex)
        {
            return new ToolResponse(Error: $"Network error while fetching URL: {ex.Message}");
        }
        catch (Exception ex)
        {
            return new ToolResponse(Error: $"An unexpected error occurred during browsing: {ex.Message}");
        }
    }
}
