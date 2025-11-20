using Mscc.GenerativeAI;
using SovereignWorkshop.Core.Models.Responses;
using SovereignWorkshopServer.Models.Responses;

namespace SovereignWorkshopServer.Utils.Converters;

public static class GoogleResponseConverter
{
    public static LLMResponse ToLLMResponse(GenerateContentResponse response)
    {
        if (response == null) return new LLMResponse { Content = string.Empty };

        var resultParts = new List<string>();
        var finishReasons = new List<string>();
        var meta = new Dictionary<string, string?>();

        try
        {
            if (!string.IsNullOrWhiteSpace(response.ResponseId))
                meta["responseId"] = response.ResponseId;
            if (!string.IsNullOrWhiteSpace(response.ModelVersion))
                meta["modelVersion"] = response.ModelVersion;
        }
        catch { /* ignore */ }

        if (response.Candidates != null && response.Candidates.Count > 0)
        {
            var primary = response.Candidates[0];

            if (primary.FinishReason != null)
                finishReasons.Add(primary.FinishReason.ToString());

            if (primary.Content?.Parts != null && primary.Content.Parts.Count > 0)
            {
                foreach (var part in primary.Content.Parts)
                {
                    if (part == null) continue;
                    if (!string.IsNullOrEmpty(part.Text))
                    {
                        resultParts.Add(part.Text);
                    }
                }
            }

            if (response.Candidates.Count > 1)
            {
                for (int i = 1; i < response.Candidates.Count; i++)
                {
                    var cand = response.Candidates[i];
                    if (cand == null) continue;
                    if (cand.FinishReason != null) finishReasons.Add(cand.FinishReason.ToString());
                    if (cand.Content?.Parts != null && cand.Content.Parts.Count > 0)
                    {
                        resultParts.Add("\n");
                        foreach (var part in cand.Content.Parts)
                        {
                            if (!string.IsNullOrEmpty(part.Text))
                                resultParts.Add(part.Text);
                        }
                    }
                }
            }
        }

        var resultText = string.Join("", resultParts).TrimEnd('\0');

        if (finishReasons.Any())
        {
            meta["finishReasons"] = string.Join(",", finishReasons.Distinct());
        }

        // Map UsageMetadata explicitly using provided field names
        try
        {
            if (response.UsageMetadata != null)
            {
                meta["usage_promptTokenCount"] = response.UsageMetadata.PromptTokenCount.ToString();
                meta["usage_candidatesTokenCount"] = response.UsageMetadata.CandidatesTokenCount.ToString();
                meta["usage_totalTokenCount"] = response.UsageMetadata.TotalTokenCount.ToString();
                meta["usage_textCount"] = response.UsageMetadata.TextCount.ToString();
                // ... other useful metrics can be added if desired
            }
        }
        catch { /* ignore when SDK shape differs */ }

        var llm = new LLMResponse
        {
            Content = resultText,
            Metadata = meta.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value ?? string.Empty)
        };

        // Prefer candidates token count as the output token count if present, otherwise total.
        try
        {
            if (response.UsageMetadata != null)
            {
                if (response.UsageMetadata.CandidatesTokenCount > 0)
                    llm.TokenCount = response.UsageMetadata.CandidatesTokenCount;
                else if (response.UsageMetadata.TotalTokenCount > 0)
                    llm.TokenCount = response.UsageMetadata.TotalTokenCount;
            }
        }
        catch { /* ignore */ }

        return llm;
    }
}