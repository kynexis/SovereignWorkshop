namespace SovereignWorkshop.Core.Models.Librarian
{
    public class RetrieveResponse
    {
        public List<string> Contexts { get; set; } = new List<string>();
        public string? CollectionName { get; set; }
        /// <summary>
        /// Synthesized context produced by the Librarian LLM after reranking and synthesis.
        /// </summary>
        public string? SynthesizedContext { get; set; }
    }
}
