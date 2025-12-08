using System.ComponentModel;
using Microsoft.SemanticKernel;

namespace SovereignWorkshop.Chat.Services.Plugins;

public class ContextProcessingPlugin
{
    [KernelFunction, Description("Synthesizes a list of retrieved context chunks into a single, coherent narrative relevant to the user's query.")]
    public static string SynthesizeContext(
        [Description("The user's original query")] string userQuery,
        [Description("A list of raw context chunks retrieved from a vector database")] List<string> contextChunks)
    {
        // This native function simply prepares the input for a semantic function (prompt).
        // The planner will use this to structure the data before calling the LLM.
        // For now, we are just returning a placeholder. The actual LLM call will be orchestrated by the planner
        // using a prompt that leverages this function's output.
        return $"User Query: {userQuery}\n\n--- Retrieved Chunks ---\n{string.Join("\n---\\n", contextChunks ?? new List<string>())}";
    }
}