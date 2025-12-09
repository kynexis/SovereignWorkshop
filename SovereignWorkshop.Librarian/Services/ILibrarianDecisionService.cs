using System;
using System.Threading;
using System.Threading.Tasks;
using SovereignWorkshop.Librarian.Data;

namespace SovereignWorkshop.Librarian.Services
{
    public enum DecisionAction
    {
        Accept,
        Reject,
        Merge,
        Append,
        NeedsHumanReview
    }

    public class DecisionResult
    {
        public DecisionAction Action { get; set; }
        public string Reasoning { get; set; } = string.Empty;
        public string RawModelResponse { get; set; } = string.Empty;
        public DateTime DecisionUtc { get; set; } = DateTime.UtcNow;
    }

    public interface ILibrarianDecisionService
    {
        /// <summary>
        /// Evaluate a revelation (by id) using the librarian model.
        /// This method persists an ArchivalDecision row and returns the decision.
        /// It is safe to call asynchronously from the background worker.
        /// </summary>
        /// // Optional archivalDecisionId: when provided the service should update that existing row instead of inserting a new one.
        Task<DecisionResult> EvaluateAsync(Guid revelationItemId, string contextText, Guid? archivalDecisionId = null,
            CancellationToken cancellationToken = default);
    }
}