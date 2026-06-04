In **OpenCode**, subagents are specialized assistant instances designed to handle targeted workflows—such as codebase exploration, code reviews, or testing—without overwhelming the main session.

When running on a **single model instance** (for example, using a single local model via Ollama or a single commercial model like Claude Sonnet/GPT-5 for the entire pipeline), OpenCode manages delegation through a combination of **context isolation**, **tool-level orchestration**, and **dynamic role definition**.

---

### 1. The Delegation Mechanism: The `task` Tool
The primary mechanism for delegation is a built-in OpenCode tool called `task` (or `TaskTool`).
* When a primary agent (like `Build` or `Plan`) determines that a job is best solved by a specialized helper, it calls the `task` tool.
* The argument for this tool call includes the target subagent's name (e.g., `explore`) and a precise starter prompt defining the scope of the subtask.
* Under the hood, OpenCode intercepts this tool execution and spawns a **new session/thread**.

### 2. Orchestration on a Single Model Instance
When the system is configured to use only a single model instance, it doesn't switch to a different LLM. Instead, it alters how the model is called and what information it can access:

* **Context Isolation (A Fresh Thread):** Instead of continuing the main conversation (which may already have thousands of tokens of chat history), OpenCode makes a brand-new API request or local generation call to the model. This fresh thread starts with a clean slate, containing only the subagent's unique system instructions and the task prompt.
* **System Prompt Adaptation:** The same model instance is given a temporary "personality shift." If a primary agent is operating under a broad developer prompt, the spawned subagent call is wrapped in a highly specific system prompt (e.g., the `explore` subagent’s read-only and analytical instructions).
* **Tool Set Restricting (The Tool Schema):** When OpenCode queries the model for the subagent, it passes a modified list of available tools in the API payload. For example, write/edit tools are omitted from the tool definitions sent to the model during an exploration task, ensuring the model cannot attempt to modify files.

Once the subagent loop finishes its task, its final summary is returned as the tool output of the original `task` call. The primary agent's context is updated *only* with this synthesized result, keeping the parent's context clean and avoiding "context pollution" or "context rot".

---

### 3. Example in Action: The "Explore" Subagent Task
The built-in `@explore` subagent is a classic example of this delegation workflow. It is configured specifically as a **fast, read-only agent for exploring codebases**.

#### The Step-by-Step Workflow:
1. **Trigger:** You ask the primary agent (`Build` or `Plan`) to implement a feature. The primary agent realizes it doesn't know where the relevant logic lives.
2. **Delegation:** The primary agent calls the `task` tool with a payload:
   ```json
   {
     "agent": "explore",
     "prompt": "Find where the router configuration is defined and list the file paths."
   }
   ```
3. **Execution (The Isolated Loop):** OpenCode spawns the `explore` subagent.
    * **System Prompt:** It receives the system prompt for `@explore` (focusing on fast, systematic analysis).
    * **Restricted Tools:** The API payload limits the tools to read-only capabilities (e.g., `grep`, `glob`, `read`) while explicitly blocking write tools like `edit`, `patch`, or `bash`.
    * **Execution:** Using the single model, OpenCode runs a localized "agent loop" where the model queries the directory structure and reads files.
4. **Aggregation:** Once the `explore` agent finds the router files, it drafts a concise markdown summary.
5. **Resolution:** This summary is returned to the primary agent's context. The primary agent receives the answer: *"I found the router config in `src/router/index.ts`."* It can now proceed with the implementation, having never "seen" the raw files or search outputs that the subagent waded through.

### Summary of Benefits in a Single-Model Setup
By orchestrating subagents this way on a single model, OpenCode achieves:
* **Context Efficiency:** The parent agent saves thousands of tokens because it doesn't have to ingest raw search/grep outputs.
* **Safety Boundaries:** The model is structurally prevented from making accidental edits during the exploration phase because those tools simply are not exposed in the subagent's API schema.
* **Task Focus:** Swapping system instructions ensures the model concentrates strictly on searching and parsing without getting distracted by the broader coding goal.


---

It is a very common bottleneck in agentic workflows. When an agent searches a codebase, reading multiple files and running `grep` commands, the raw tool outputs can easily consume 10,000+ tokens. If that entire search history remains in the model's main context window, it not only wastes tokens and increases latency, but it also degrades the model's attention (often called "lost in the middle" or "context rot").

Adapting this "transient subagent" pattern to a two-slot `llama-server` setup (Inspector/Coder) is highly feasible and can significantly improve performance.

---

### How to Map This to an Inspector/Coder Setup

In your current architecture, you can treat your **Inspector** slot as the dynamic agent that runs these transient, isolated tasks, while the **Coder** slot maintains the high-level, clean state of the implementation.

An implementation pattern for this using your existing `llama-server` slots could look like this:

#### 1. The Delegation Flow
Instead of having the "Coder" directly run searches or read entire files into its memory:
1. The **Coder** slot determines it needs information (e.g., *"I need to know how the authentication middleware is structured before I can edit the route"*).
2. Your orchestrator halts the Coder's thread and formats a target prompt for the **Inspector** slot.

#### 2. Running an Isolated Session on the Inspector
Instead of letting the Inspector carry a continuous, bloated conversation history:
1. **Initialize a clean session:** Send a request to the Inspector slot with a fresh system prompt (e.g., *"You are a precise, read-only code analyzer. Find the requested information using your tools, then output only a concise summary. Do not write code."*).
2. **Execute the tool loop:** Let the Inspector run its search/read tools. During this loop, the Inspector's slot context will bloat with raw file contents and search results—**which is completely fine**, because this is an isolated, temporary scratchpad.
3. **The Condensation Instruction:** Once the Inspector finds the target information, your orchestrator triggers a final completion call to the Inspector slot: *"Based on the files you just read, write a concise, 1-paragraph summary of the architecture and paste only the relevant interface definitions."*

#### 3. Resolving and Wiping State
1. Your orchestrator captures that condensed summary from the Inspector.
2. The orchestrator feeds **only** that summary back to the **Coder** slot as the answer to its original query.
3. **The crucial step:** You wipe or reset the conversation history for the Inspector slot (or let the next task overwrite it). The raw file contents and `grep` outputs are discarded, never touching the Coder's context.

---

### Optimizing This on `llama-server`

Because `llama-server` handles parallel slots and prompt caching very efficiently, you can optimize this state-management pattern:

* **Leverage Prompt Caching (`--prompt-cache`):**
  When you reset the Inspector slot for a new search, you don't want to pay the prefill cost for the system prompt and tool definitions every time. By keeping the system prompt and tool definitions identical across search tasks, `llama.cpp` will cache that prefix. Wiping the *history* (the raw tool outputs and file contents) will be incredibly fast because the server only needs to process the new search query.
* **Slot Separation:**
  By keeping the "Coder" on Slot 0 and the "Inspector" on Slot 1, the Coder's KV cache is never invalidated or evicted by the massive context spikes generated during deep codebase searches. The Coder retains its long-term plan and code-generation context perfectly intact, resulting in much faster time-to-first-token (TTFT) when it is time to write the actual code.

### Example Orchestrator Logic (Pseudocode)

```python
# Coder determines it needs info
coder_query = "Find the database schema for the 'users' table."

# 1. Spawn isolated session on Inspector (Slot 1)
inspector_history = [
    {"role": "system", "content": "You are a read-only codebase explorer. Use grep/read tools. Be concise."},
    {"role": "user", "content": coder_query}
]

# 2. Run Inspector tool loop (context bloats here on Slot 1)
while inspector_needs_tools:
    response = llama_server.chat(slot=1, messages=inspector_history)
    # ... execute tools (grep, read_file) ...
    inspector_history.append(tool_output)

# 3. Force condensation
inspector_history.append({"role": "user", "content": "Summarize your findings in under 150 words."})
final_summary = llama_server.chat(slot=1, messages=inspector_history)

# 4. Feed ONLY the summary to Coder (Slot 0)
coder_history.append({"role": "user", "content": f"Search Results: {final_summary['content']}"})

# 5. Clear Inspector history for the next task
inspector_history = [] 
```

Implementing this layer of session isolation in your orchestrator should immediately notice a drop in the Coder's context usage, leading to cleaner code generation and fewer hallucinations.