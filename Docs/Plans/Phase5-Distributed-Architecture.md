### Phase 5 (Revised): The Tool-Enabled Agentic Loop

**Objective:** Fully integrate external tooling capabilities for web and IDE interaction by establishing a robust, distributed tool-calling architecture. This phase transitions the system from a simple chat model to a true agentic framework, using `agent-framework` as the foundation for future "Plan/Act" cycles.

---

### Phase 5.A: Web Tooling Integration (The World-Aware Agent)

**Objective:** Grant the agent the ability to search the web for up-to-date information and browse specific URLs to gather context, using the `SovereignMCPServer` as the execution engine.

| Task ID | Task Description | Key Components | Acceptance Criteria |
| :--- | :--- | :--- | :--- |
| **5.1** | **Define Core Web Tool Contracts** | `SovereignWorkshop.Core` | In the shared library, define interfaces for the new capabilities: <br> `public interface IWebSearchTool { Task<string> ExecuteAsync(string query); }` <br> `public interface IWebBrowseTool { Task<string> ExecuteAsync(string url); }` |
| **5.2** | **Implement Web Tools in MCPServer** | `SovereignMCPServer` | Create new classes in a `Tools/Web` folder: <br> 1. **`GoogleWebSearchTool.cs`**: Implements `IWebSearchTool`. Uses `HttpClient` to call a search API (e.g., Google Custom Search, SerpApi) and formats the results (links, snippets) into a clean string. <br> 2. **`ContentBrowseTool.cs`**: Implements `IWebBrowseTool`. Uses `HttpClient` with a library like `HtmlAgilityPack` to fetch and parse the main textual content from a URL, stripping HTML tags. |
| **5.3** | **Expose Web Tools via MCP API** | `SovereignMCPServer` | Create a new `WebToolsController.cs`. <br> 1. Expose `POST /mcp/tools/web_search` which takes a query and invokes `IWebSearchTool`. <br> 2. Expose `POST /mcp/tools/web_browse` which takes a URL and invokes `IWebBrowseTool`. <br> These endpoints are for server-to-server communication only. |

---

### Phase 5.B: IDE Integration & Contextual Tools (The Code-Aware Agent)

**Objective:** Enable the agent to interact directly with the developer's IDE to read and understand the project structure and file contents.

| Task ID | Task Description | Key Components | Acceptance Criteria |
| :--- | :--- | :--- | :--- |
| **5.4** | **Define Core IDE Tool Contracts** | `SovereignWorkshop.Core` | Define interfaces for file interactions: <br> `public interface IReadFileTool { Task<string> ExecuteAsync(string path); }` <br> `public interface ISearchFilesTool { Task<List<string>> ExecuteAsync(string pattern); }` |
| **5.5** | **Implement IDE Tool Proxies in MCPServer** | `SovereignMCPServer` | Create `IdeToolsController.cs`: <br> 1. Expose `POST /mcp/tools/read_file`. This endpoint does not contain the logic itself; it validates the request and forwards it to the connected `SovereignEmissary` plugin. <br> 2. Expose `POST /mcp/tools/search_files`. This endpoint likewise forwards the file search pattern to the plugin. |
| **5.6** | **Implement Emissary Backend Bridge** | `SovereignEmissary` (Kotlin) | 1. Establish a persistent connection (WebSocket recommended) from the Rider plugin to the `SovereignMCPServer`. <br> 2. Implement message handlers in the plugin to listen for `read_file` and `search_files` commands. <br> 3. Use the IntelliJ Platform SDK (`VfsUtil`, `FilenameIndex`) to perform the requested file operations. <br> 4. Send the results back to `SovereignMCPServer` over the connection. |
| **5.7** | **Implement Manual Context Injection** | `SovereignEmissary`, `SovereignWorkshop.Server` | 1. In Rider, create a right-click editor action ("Push to Workshop"). <br> 2. When triggered, this action will make a direct HTTP call to a new endpoint on `SovereignWorkshop.Server` (e.g., `POST /api/v1/chat/inject-context`). <br> 3. The main server then adds the provided code snippet to the current chat session's context. |

---

### Phase 5.C: Agent-Framework Foundation

**Objective:** Replace the direct LLM call pipeline with the `agent-framework` to provide a formal structure for agentic loops, tool definitions, and tool execution.

| Task ID | Task Description | Key Components | Acceptance Criteria |
| :--- | :--- | :--- | :--- |
| **5.8** | **Create Agent-Framework Adapter** | `SovereignWorkshop.Adapters` | Create `AgentFrameworkAdapter.cs`. <br> 1. This class will implement `Microsoft.AgentFramework.IChatClient`. <br> 2. Its constructor will take your existing `ILlmClient` abstraction as a dependency. <br> 3. It will translate `agent-framework`'s request objects into the format your `ILlmClient` expects (for llama.cpp) and translate the responses back. This bridges your existing infrastructure to the new framework. |
| | <details><summary><b>Developer Note: Qwen3 Chat Template for Tool Calling</b></summary>The core responsibility of the `AgentFrameworkAdapter` is to strictly adhere to the native Qwen3 chat template for tool interactions. This is non-negotiable for reliable performance.<br><br>**Prompt Generation:**<br><ul><li>The adapter must format the system prompt to include the `<tools>` XML block.</li><li>Inside this block, each tool provided by the `ToolRegistryService` must be serialized into its JSON representation.</li></ul>**Response Parsing:**<br><ul><li>The adapter must parse the LLM's output to detect and extract the JSON payload from within the `<tool_call>...</tool_call>` XML tags.</li><li>This extracted payload will then be used to invoke the correct tool via the central handler.</li></ul>**Result Injection:**<br><ul><li>After a tool is executed, the adapter must format the result into a `<tool_response>...</tool_response>` block and place it inside a new `user` message for the next turn in the conversation.</li></ul>This ensures the agent leverages the model's fine-tuning for function calling, rather than relying on generic prompting. </details> | | |
| **5.9** | **Implement Central Tool Registry** | `SovereignWorkshop.Server` | Create a `ToolRegistryService.cs`. <br> 1. This service will be responsible for defining all available tools to the agent (`web_search`, `read_file`, etc.). <br> 2. For each tool, it will store its name, a JSON schema description (for the Qwen template), and the `MCPServer` endpoint URL (`http://localhost:5150/mcp/tools/web_search`). |
| **5.10** | **Refactor Chat Handler to Use Agent** | `SovereignWorkshop.Server` / `ChatRequestHandler.cs` | 1. **Remove direct `ILlmClient` calls.** <br> 2. Inject the `ToolRegistryService` and the `AgentFrameworkAdapter`. <br> 3. Create a `Microsoft.AgentFramework.Agent` instance. <br> 4. **Register Tools:** Get the tool definitions from the registry and provide them to the agent. <br> 5. **Define Tool Invocation:** The agent's tool invocation logic will use the `ToolRegistryService` to find the correct endpoint for a given tool name and use a typed `HttpClient` to call the `SovereignMCPServer`. |
| **5.11** | **Initiate the Agentic Loop** | `SovereignWorkshop.Server` / `ChatRequestHandler.cs` | 1. Instead of a single call, the main processing logic will now be `await agent.InvokeAsync(messages)`. <br> 2. The `agent-framework` will now automatically handle the entire loop: sending the prompt with tool definitions, parsing the LLM response, invoking your tool logic via the handler from 5.10, and looping until a final text answer is generated. <br> 3. The final response is then streamed back to the UI. |

---