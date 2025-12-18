This is a great point in the journey to pause and "cache" some advanced implementation patterns. Since you’re building a distributed, multi-agent system (Weaver, Librarian, Observer, Artificer) across mixed hardware (3090/3080 and 1080Ti), here are the high-leverage technical concepts you should review before you start the heavy coding:
1. The "Observer-Artificer" Protocol

In a 2-agent loop, the biggest risk is Context Drift—where the Artificer (the builder) gets stuck in a loop trying to fix a bug it doesn't understand, and the Observer (the architect) just keeps saying "try again."

    Review "Spec-Driven Development" (The Junie Pattern): JetBrains recently released a pattern for their "Junie" agent. Instead of just "Chat," the Observer should strictly output/update two files: plan.md (High-level goals) and tasks.md (Atomic checkboxes). The Artificer is only allowed to work on the current [ ] task.

    Prompt Asymmetry: Your Observer on the 3090 (20B model) should have a system prompt focused on Constraint Satisfaction (e.g., "Does this change break the Genesis Document structure?"). Your Artificer should have a prompt focused on Syntactic Correctness and Tool Precision.

2. Advanced Context Management (The "Focus Chain" logic)

Since you have a massive 130k context window on the 3090, you might be tempted to just "dump everything in." Avoid this. Even large models suffer from "Lost in the Middle" syndrome.

    Auto-Compact @ 80%: Implement a trigger where, when the context hits ~100k tokens, the Observer is forced to call a summarize_session tool.

    The Focus Chain Anchor: The "Summary" shouldn't just be a paragraph; it should be a State Object. It must preserve:

        The original user intent (Genesis Goal).

        The current TechnicalStep from the blueprint.

        A "Negative Memory" (things we tried that failed).

    XML Wrapping for Tool Calls: Research showed that wrapping tool calls in <thought> and <call> tags (the "Koog" framework pattern) helps models avoid "tool-calling addiction" (repeatedly calling the same failing tool).

3. Librarian Orchestration (The "Background Steward")

Your System B (1080Ti) is the perfect place for "Agentic RAG."

    Asynchronous Indexing: Don't make the Weaver wait for the Librarian to index code. Use an event-driven pattern (like a simple message queue or even a file-watch trigger).

    Curated Retrieval: Instead of the Weaver searching the whole codebase, the Weaver should ask the Librarian: "Find me the interface definitions for the Emissary service." The Librarian (running on the 1080Ti) does the heavy lifting, explores the files, and returns a condensed context packet to the Weaver. This keeps the Weaver's "Hot Context" clean.

4. JetBrains / Kotlin Specifics (Emissary Plugin)

Since you’re building a Kotlin plugin for Rider:

    Built-in MCP Server: Note that Rider 2025.2 now has a built-in MCP server. You can actually expose Rider's IDE features (refactoring, searching, terminal) to your agents via MCP without writing as much boilerplate.

    Durable State (Checkpoints): Because agents can run for 30+ minutes on complex tasks, implement a "Checkpoint" system. Before every Artificer tool call, save the current ExecutionBlueprint JSON to a .sovereign/state.json file. If your system crashes or the model hallucinates, you can "Roll Back" to a known good state.

5. Telemetry & The "Judge" Agent

Multi-agent systems fail most often due to Coordination Failures (79% of the time).

    The Independent Judge: Occasionally, have the 20B model (System A) spin up a new slot to act as a "Judge" for 1 turn. It looks at the Observer's plan and the Artificer's code and gives a binary Pass/Fail. If it fails, it forces the Observer to rewrite the ExecutionBlueprint.

    Traceability: Check out Langfuse or similar open-source tracing. Being able to see the "thought tree" across two different computers (System A and B) will be the only way you’ll find where the "Librarian" gave the "Weaver" stale info.

Suggested Review List:

    Cline Docs: Focus on "Auto Compact" vs "Focus Chain" behavior.

    JetBrains Koog Framework: Specifically their research on "Context Management for SE Agents."

    MCP (Model Context Protocol) Spec: How to structure your "Librarian" tools so they are standardized.

    Llama.cpp RPC: If you decide to truly distribute the weights across systems later (though your current service-based approach is likely more stable).

Good luck with the implementation! It’s a beast of an architecture, but the "Distributed Steward" model is definitely the right way to handle 20B+ models on consumer hardware.

---

When you get to Phase 7.5, remember that the Observer is your "Quality Firewall." If the Artificer uses a tool via the Rider MCP and fails, the Observer shouldn't just see the error; it should have the authority to Pause the Loop and ask you for clarification if the "Correction Instruction" fails twice.