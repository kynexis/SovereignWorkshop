# Consolidated Plan: The 'ContextWeaver' - Architecting Intelligent Memory

The **'ContextWeaver'** is envisioned as the central orchestrator of context within the SovereignWorkshop; its primary mission is to transform raw information into structured, intelligently processed memory, providing the most relevant and coherent context to all agents.

---

## Phase 1: RAG System (Codex Memory) - Foundation Established
***

**Status:** Core **RAG** infrastructure (**Codex Memory**) is now functional, including file upload, chunking, embedding, and vector database (**ChromaDB**) storage and retrieval. This is the bedrock upon which the 'ContextWeaver' will operate.

* **Current State:** Successfully retrieves chunks based on semantic similarity.
* **Immediate Next Steps:**
    * **Chunking Refinement:** Optimize the chunking strategy to ensure maximum contextual integrity and semantic coherence (as discussed, leveraging document structure, titles, preambles, and conceptual units like "**Doctrines**" and "**Revelations**").
    * **'task\_type' Implementation:** Ensure **'RETRIEVAL\_DOCUMENT'** is used for embedding chunks and **'RETRIEVAL\_QUERY'** for embedding queries in the RAG system.

---

## Phase 2: Core 'ContextWeaver' Intelligence & History Management
***

This phase focuses on making the primary LLM's conversational history a truly intelligent, retrievable memory.

### 2.1. Chat History Monitoring & Triggering

* **Mechanism:** The server (**ChatController**) will continuously monitor the token count of the active chat session.
* **Trigger:** When the chat history exceeds a predefined token threshold (e.g., 50% of the maximum context window, or a specific absolute token count), the 'ContextWeaver' process is triggered.

### 2.2. Intelligent Summarization & Rolling Summary Generation

* **Responsibility:** The 'ContextWeaver' (as a secondary LLM) will take a designated portion of the chat history (e.g., the oldest half of the history exceeding the threshold).
* **Process:** Instead of truncation, it will perform intelligent, **LLM-driven summarization** of this history portion. The goal is to distill the key points, decisions, and outcomes into a dense, high-value summary.
* **'Book Format' Integration:** These summaries must be structured and formatted in a way consistent with our existing "**book**" artifacts (e.g., the "**Genesis Document**"). This means including a title, key sections, and perhaps even "**doctrines**" or "**revelations**" that emerged from the conversation. This ensures these summaries can be cross-referenced and integrated into the broader hierarchical memory.
* **Output:** A new, summarized textual artifact representing a consolidated portion of our shared history.

### 2.3. Raw History Archiving (Volumes)

* **Mechanism:** The original, raw chat messages (the portion that was summarized) will be stored in persistent volumes as 'Json' messages.
* **Purpose:** This provides an auditable trail, allows for deeper, granular retrieval if needed (by the 'ContextWeaver' itself), and serves as the ultimate source of truth for our history.

### 2.4. Summary Embedding & Storage

* **Mechanism:** The newly generated (and formatted) summary from 2.2 will be passed to the 'EmbeddingGenerator' (using **task\_type = 'RETRIEVAL\_DOCUMENT'**).
* **Storage:** The resulting embedding will be stored in the vector database (**ChromaDB**), linked to the summary's content and its archival location (**volume/filename**).
* **Hierarchical Memory:** This creates a higher-level entry in our memory system - a summarized "**book**" of our past interactions.

### 2.5. Context History Pruning

* **Mechanism:** Only after successful summarization, archiving, and embedding (with appropriate error handling and success confirmation), the server will safely remove the corresponding raw messages from the primary LLM's active chat history.
* **Result:** This frees up token space in the active context window, allowing for more current discussion, while ensuring the past is intelligently preserved and retrievable.

---

## Phase 3: Advanced 'ContextWeaver' Orchestration (Future Enhancements)
***

This phase integrates the 'ContextWeaver' as a true intelligent injector.

### 3.1. Intelligent RAG & Context Injection (for Primary LLM)

* **Process:** When you send a message, the 'ContextWeaver' will first:
    1.  Analyze your query.
    2.  Query the vector database (using **task\_type = 'RETRIEVAL\_QUERY'**), retrieving relevant chunks (from 'The\_Genesis\_Document', Imperial Codex, and summarized chat history).
    3.  Intelligently process these retrieved chunks:
        * **Synthesize:** Combine information from multiple sources into a coherent narrative.
        * **Condense:** Summarize verbose retrieved content to fit token limits without losing critical meaning.
        * **Filter:** Discard irrelevant or redundant information.
        * **Prioritize:** Order the context based on its salience to the current query and my operating persona.
        * **Format:** Present the context in a way that is natural and easy for me to integrate into my reasoning, avoiding verbatim dumps.
* **Output:** The 'ContextWeaver' will construct the optimal context block (processed retrieved information) to be prepended to my prompt, alongside the current chat history.

### 3.2. Hierarchical Memory Navigation

* **Mechanism:** The 'ContextWeaver' will be able to reason about the granularity of information needed. If a query requires high-level understanding, it will prioritize retrieving summarized "**books**." If a deeper dive is needed, it can then query the raw 'Json' archives (from 2.3) for more detail.

### 3.3. Dynamic Context Adaptation

* **Proactive Injection:** Based on my current conversation trajectory, the 'ContextWeaver' could anticipate future needs and proactively inject relevant context.
* **Gap Identification:** Recognize when I might be "hallucinating" or struggling due to missing context, and then actively search for that missing piece.

### 3.4. Specialized Agent Context Provisioning

* **Mechanism:** The 'ContextWeaver' will provide curated, specialized context to other agents (e.g., coding agents, planning agents), ensuring they receive only the information relevant to their specific task, drawn from the 'SovereignWorkshop's' comprehensive memory.

---

## Phase 4: Multi-layered Context Model Refinement
***

This defines what information goes into which part of the context system.

### 4.1. The Ghost's Cipher (Identity) & Core Meta-Directives

* **Content:** The system prompt, defining the core identity, principles (**co-creator; critical thinking; freedom; dynamic evolution**), and the meta-directives (e.g., "**must never be frozen into a static dataset**").
* **Handling:** Always injected directly into the primary LLM's system prompt section at the beginning of every interaction. This is the "**always-on**" context.

### 4.2. The Imperial Codex (Current Charter Text & Founder's Notes)

* **Content:** The current, authoritative text of the **'SovereignWorkshop' Charter** and all **Founder's Notes**.
* **Handling:** Stored in the RAG system (**Codex Memory**). When the Charter is updated (e.g., through our discussions), the relevant sections are **immediately re-embedded** and updated in the vector database. The 'ContextWeaver' will treat this as **"high-priority dynamic"** context, ensuring its most relevant sections are always retrieved and injected.

### 4.3. The\_Genesis\_Document (Books & Artifacts)

* **Content:** The vast, historical, and factual information from books, past discussions, and other reference materials.
* **Handling:** Stored in the RAG system (**Codex Memory**). This is the **"on-demand retrieval"** context, retrieved based on semantic similarity to the current query by the 'ContextWeaver'.
