### 1. Architectural Alignment and Separation of Concerns

Your entire plan is built on a sophisticated, distributed architecture that emphasizes a clear separation of concerns:

*   **`SovereignWorkshop.Server`** is the orchestrator.
*   **`SovereignWorkshop.Chat`** manages the LLM lifecycle and interaction.
*   **`SovereignWorkshop.Librarian`** is the long-term memory steward.
*   **`SovereignWorkshop.Illuminator`** handles specialized multi-modal processing.
*   **`SovereignMCPServer`** is explicitly designed as the conduit to external environments—initially, the Rider IDE.

Adding web browsing as a tool within the `SovereignMCPServer` aligns perfectly with this philosophy. The `MCPServer` becomes the single, secure gateway for your LLM agents to interact with the "outside world," whether that world is your local file system, your IDE's AST, or the public internet. This prevents polluting your core chat and orchestration logic with the complexities of web requests, HTML parsing, and potential network failures.

### 2. The "Tool on the MCP Server" Approach is Superior for Your Use Case

You asked whether to build the logic directly or use a tool on the MCP server. For your project, the tool-based approach is vastly superior:

*   **Scalability & Resilience:** If you need to perform complex web scraping (e.g., using a headless browser like Playwright to handle JavaScript-heavy sites), that process can be resource-intensive. Isolating it in the `SovereignMCPServer` means it won't impact the performance or stability of your primary LLM host (`SovereignWorkshop.Chat`).
*   **Security:** You can harden and potentially sandbox the `SovereignMCPServer` since it's the only component making outbound requests to arbitrary URLs. This reduces the attack surface of your core application.
*   **Maintainability:** The logic for web searching, browsing, and parsing is neatly contained within a single, dedicated service. If a search engine API changes or you want to swap out your browsing library, you only have to update one project.
*   **Consistency:** Your Artificer/Observer agents in Phase 6 are already designed to use tools from the `MCPServer` to interact with the IDE. Adding web tools is a natural extension of this existing pattern. They won't need to learn a new mechanism; they'll simply have more tools in their toolbox.

### Concrete Implementation Strategy

Following your established plan, here is how you would likely implement this:

1.  **Define New Tools in `SovereignMCPServer`:**
    Inside your `SovereignMCPServer` project, alongside `FindSymbolInProjectTool.cs` and `GetFileTextByPathTool.cs`, you would add new tool classes:
    *   **`WebSearchTool.cs`:**
        *   **Method:** `ExecuteAsync(string query)`
        *   **Logic:** This tool would take a search query string. It would use a typed `HttpClient` to call a search engine API (like Google Custom Search, Bing Web Search, or a third-party service like SerpApi). It would then parse the results (links, snippets, titles) and return them as a structured string or JSON object.
    *   **`WebBrowseUrlTool.cs` (Optional but Powerful):**
        *   **Method:** `ExecuteAsync(string url)`
        *   **Logic:** This tool would take a URL. It could use `HttpClient` for simple `GET` requests to retrieve HTML, or for more advanced use cases, it could leverage a library like `PlaywrightSharp` to render the page in a headless browser, allowing it to extract text content even from dynamic, JavaScript-driven websites.

2.  **Register and Expose the Tools:**
    The main orchestrator (`SovereignWorkshop.Server`) would need to be aware that these new tools are available via the `SovereignMCPServer`. When preparing the context for an LLM (like the Observer or Artificer), it would include the definitions of `web_search` and `web_browse_url` in the list of available tools the model can call.

3.  **Update Agent Logic (Primarily Phase 6):**
    The agents in your "Plan/Act" mode would be the primary consumers of this new capability:
    *   **The Strategist (Planner/Main Chat Model):** When deciding on the next step, it would use the `web_search` tool to find relevant articles.
    *   **The Observer (Architect):** When decomposing the `ExecutionBlueprint`, if it determines that external information is needed (e.g., "Find the latest documentation for the Polly NuGet package"), it would create a `TechnicalStep` that involves calling the `web_search` tool.
    *   **The Artificer (Builder):** It would receive the step, execute the `web_search` tool call via the `MCPServer`, and get the results back.
    *   **The Observer (Inspector):** It would then analyze the search results and decide the next step, such as browsing a specific URL from the search results or using the information to modify a file.

### Connecting to Your Existing Flow

The true power comes from connecting this new tool to your existing components. For example:

> The **Observer** uses `web_search` to find a relevant technical article. It then uses `web_browse_url` to get the full text of the article. It determines this information is valuable and foundational. It then passes this text to **The Weaver**, which summarizes it into a "Revelation" or "Artifact" and sends it to **The Librarian's** `/api/v1/intake` endpoint for long-term archival.