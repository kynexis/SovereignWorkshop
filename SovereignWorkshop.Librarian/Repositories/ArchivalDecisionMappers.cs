using System;
using SovereignWorkshop.Core.Models.Librarian;
using SovereignWorkshop.Librarian.Data;
using SovereignWorkshop.Librarian.Data.Entities;
using static SovereignWorkshop.Librarian.Repositories.ArchivalDecisionHelpers;

namespace SovereignWorkshop.Librarian.Repositories
{
    public static class ArchivalDecisionMappers
    {
        public static ArchivalDecisionDto ToDto(this ArchivalDecision src, int detailsSummaryMax = 400)
        {
            if (src == null) return null!;

            var dto = new ArchivalDecisionDto
            {
                Id = src.Id,
                RevelationItemId = src.RevelationItemId,
                Decision = src.Decision ?? string.Empty,
                Reason = src.Reason,
                DetailsJson = src.DetailsJson,
                CreatedUtc = src.CreatedUtc,
                UpdatedUtc = src.UpdatedUtc,
                ReviewedBy = src.ReviewedBy
            };

            if (!string.IsNullOrWhiteSpace(src.DetailsJson))
            {
                var plain = src.DetailsJson.Trim();
                if (plain.Length <= detailsSummaryMax) dto.DetailsSummary = plain;
                else dto.DetailsSummary = plain.Substring(0, detailsSummaryMax) + "...";

                // Try to parse typed DecisionDetails and expose on DTO for admin consumers
                var parsed = TryParseDetails(src.DetailsJson);
                if (parsed != null)
                {
                    dto.ParsedDetails = parsed;
                }
            }

            return dto;
        }
    }
}