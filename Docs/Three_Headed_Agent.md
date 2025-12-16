### How `llama-server` Slots *Actually* Work (It's about Conversation State)

You are right that `llama-server` seems to pick slots "at random." This is because you are thinking of a slot as a reserved piece of hardware, like `CUDA_VISIBLE_DEVICES=0`.

In `llama.cpp`, a **slot is a stateful conversation cache**. It's not a hardware assignment.

*   When you start a new conversation and don't provide a `slot_id` (or provide `-1`), the server finds the first *available* slot, assigns it a new conversation ID, and processes your request.
*   When you send a subsequent message for an *existing* conversation, you must provide the **same `slot_id`** you used before. The server then finds the cached KV state for that conversation, appends the new tokens, and continues generating.
*   If you send a request with a `slot_id` that is already busy processing another request, your new request will be queued.

The key takeaway is: **You, the client application, are responsible for managing which conversation lives in which slot.** The server doesn't reserve `slot_id: 0` for "Chat" and `slot_id: 1` for "Observer." It just knows that `slot_id: 0` contains the KV cache for a specific, ongoing conversation history.

This is fantastic news for your architecture.

### The "Three-Headed Agent" on One GPT-OSS Instance

Your idea of running Chat, Observer, and Artificer on a single model instance is not only possible, it's the most efficient solution. You don't need to worry about context leaking between them if you manage the slots correctly.

Here’s how you implement it in your `SovereignWorkshop.Server`:

1.  **Treat Each Agent as a Separate "Session":** In your application's state management, you will maintain three distinct conversation histories, each with its own unique slot ID.
    *   **Chat Agent:** Uses `slot_id: 0`. Its history is the user-facing conversation.
    *   **Observer Agent:** Uses `slot_id: 1`. Its history is the `ExecutionBlueprint` and the sequence of `TechnicalStep` evaluations.
    *   **Artificer Agent:** Uses `slot_id: 2`. Its history is a series of single-shot requests: "Here is a `TechnicalStep`. Execute it."

2.  **The `ChatRequestHandler` Becomes a Traffic Cop:** Your request handler will now be responsible for directing traffic to the correct slot with the correct history.

    ```csharp
    // Pseudo-code for your handler logic
    public async Task<string> ProcessRequest(string userInput, AgentMode mode)
    {
        // Get the specific agent service based on the current mode (Chat, Observer, Artificer)
        var agentService = GetAgentServiceForMode(mode);

        // The service provides the correct slot ID and conversation history
        int slotId = agentService.GetSlotId(); // e.g., returns 0 for Chat, 1 for Observer
        var conversationHistory = agentService.GetHistory();

        // Add the new user input/instruction to the history
        conversationHistory.Add(new { role = "user", content = userInput });

        // Call llama-server, explicitly telling it which conversation slot to use
        var response = await _llamaClient.GenerateAsync(
            prompt: conversationHistory,
            slot_id: slotId // This is the crucial part!
        );

        // Update the agent's history with the model's response
        agentService.UpdateHistory(response);

        return response.Content;
    }
    ```

With this pattern, you can run three (or more, up to your `-np` parallel processing limit) logically separate agents on the same model instance. Each one has its own context, its own memory, and they will never interfere with each other.