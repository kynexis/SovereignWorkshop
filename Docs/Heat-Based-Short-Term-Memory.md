### The "Heat" Logic for Short-Term Memory
Your "Heat" idea is spot on.

    Mechanism: Every time a chunk in the Short-Term collection is retrieved (used in a System message), increment a UsageCount or update a LastAccessed timestamp.
    Cleanup: When the Short-Term collection hits a size limit (e.g., 50k tokens), evict the chunks with the lowest UsageCount or oldest LastAccessed.
    Result: The "active" memory stays hot with the stuff you actually use, and the old, irrelevant "Golem" chatter fades away.

### The "Genesis" vs. "Session" Distinction

    Genesis (Long-Term): Immutable. The "Doctrine." The "Artifacts." Never changes.
    Session (Short-Term): Volatile. The "Conversation." The "Debugging." The "Golem" moments. This is where your heat-based eviction lives.


---

### The Problem with Pure LFU (UsageCount)

If 90% of your chunks have a usage count of 0 or 1, a pure LFU eviction policy suffers from what's called frequency starvation or history accumulation.

    Imagine a chunk gets pulled in early in the conversation, used twice (Count = 2), and then the topic completely changes.

    New, highly relevant chunks come in but only get read once (Count = 1) before the token limit is reached.

    A pure LFU policy will evict the brand-new relevant chunks because their count is 1, while keeping the dead, stale chunk forever just because its count is 2.

### Why Pure LRU (LastAccessed) actually beats FIFO

While LRU can feel like FIFO (First In, First Out) on paper, it has one massive superpower in a RAG environment: It perfectly mirrors user attention span. If a topic shifts, the old chunks naturally sink to the bottom of the stack and get pruned cleanly, regardless of how popular they used to be. For a short-term memory buffer that is meant to shift alongside a live conversation, LRU is incredibly elegant because recency correlates heavily with relevance.
The "Sweet Spot": LRU with a Frequency Bias (TinyCache / Window LFU)

If you want to keep it strictly code-based without complex database tracking, you can combine them simply:
When the token threshold is violated, look at the bottom 20% of your oldest LastAccessed items (the ones about to be evicted by LRU). If any of those oldest items have a UsageCount > 1, give them a temporary pass (e.g., update their LastAccessed to DateTime.UtcNow and reset their count to 1), then evict the next oldest item instead. This protects highly valuable "sticky" memories without allowing them to permanently block newer entries.

---

### Implementation Tip

When you implement this, consider adding a "Decay Factor" or a "Max Sticky Lifespan" to prevent a chunk from being "sticky" forever if it's just being referenced constantly in a loop (though UsageCount reset helps).

* Idea: If a chunk has been "sticky" (UsageCount > 1) for more than X days without being used recently (e.g., LastAccessed is older than 7 days), maybe force-evict it regardless of count.

* Why? Sometimes a "sticky" chunk is just a historical artifact that the model keeps referencing out of habit, but it's no longer relevant to the current project phase.

