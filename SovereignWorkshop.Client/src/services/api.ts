import axios from 'axios'
import type {
    ChatHubAck,
    ClientAttachment,
    ClientModelSettings,
    ClientRequestDto,
    MessageContentPartDto,
    MessageDto,
    SessionRequest,
    SessionResponse
} from '../types/chat'
import {useSettingsStore, getAgentConfigByKey} from '../store/settingsStore'
import {sendChatViaHub, streamChatViaHub} from "./hub";

const baseURL = import.meta.env.VITE_API_BASE_URL || ''

export const api = axios.create({ baseURL, withCredentials: false })

// Helper to convert File to base64 data URI
const fileToBase64 = (file: File): Promise<string> => {
    return new Promise((resolve, reject) => {
        const reader = new FileReader()
        reader.readAsDataURL(file)
        reader.onload = () => resolve(reader.result as string)
        reader.onerror = (error) => reject(error)
    })
}

// Include optional clientMessageId so the server can echo/propagate it in responses/broadcasts.
export async function buildCreateMessageRequest(
    text: string,
    attachments: ClientAttachment[],
    sessionId?: string,
    clientMessageId?: string,
    semanticRole: string = 'User'
): Promise<ClientRequestDto> {
    const contents: MessageContentPartDto[] = [{ text }]

    // Attachments: iterate and produce uniform content parts for all media types.
    for (const attachment of attachments || []) {
        try {
            // Uniformly encode as base64 data URI so the file goes through physical server storage.
            // This keeps the user chat message visual representation clean.
            const base64 = await fileToBase64(attachment.file);
            contents.push({
                dataUri: base64,
                mediaType: attachment.type || 'text/plain',
                text: attachment.file.name
            });
        } catch (err) {
            console.error('Failed to parse file upload client-side:', err);
        }
    }

    // normalize role: if UI used "system" treat it as "developer" for models that expect developer role
    const normalizedRole = semanticRole && semanticRole.toLowerCase() === 'system' ? 'developer' : semanticRole

    const role = normalizedRole.toLowerCase();

    // Gather settings from stores
    const s = useSettingsStore.getState();
    const agentConfig = getAgentConfigByKey(s.selectedAgentRole)

    const modelSettings: ClientModelSettings = {
        prompt: {
            temperature: s.temperature,
            topP: s.topP,
            topK: s.topK,
            presencePenalty: s.presencePenalty,
            frequencyPenalty: s.frequencyPenalty,
            maxTokens: s.chatMaxTokens ?? 2048,
            stream: s.streamingMode ?? false,
            enableThinking: s.enableThinking,
            reasoningBudgetTokens: s.reasoningBudgetTokens ?? undefined,
            reasoningEffort: (s as any).reasoningEffort ?? undefined, // Legacy: Retained for fallback
        },
        tools: {
            enabledCategories: s.enabledCategories
        },
        disableToolPersistence: s.disableToolPersistence,
        contextSynthesis: {
            minRelevanceScore: s.minRelevanceScore,
            temperature: s.contextSynthesisTemperature ?? undefined,
            maxOutputTokens: s.contextSynthesisMaxOutputTokens ?? undefined,
            injectedContextTokenBudget: s.contextSynthesisInjectedBudget ?? undefined,
            style: s.contextSynthesisStyle ?? undefined,
            autoCompact: s.autoCompact ?? false
        }

    };

    return {
        contents,
        semanticRole: normalizedRole,
        ghostIdentity: agentConfig?.role ?? 'Assistant',
        systemInstructions: s.systemInstructions,
        agentRole: agentConfig?.role ?? 'Assistant',
        isForModel: role === 'user' || role === 'assistant' || role === 'system' || role ==='developer' || role === 'tool',
        doNotSummarize: role === 'system' || role === 'developer' || role === 'error' || role === 'tool' || role === 'notification' || role === 'diagnostics',
        isTransient: role === 'system' || role === 'developer' || role === 'diagnostics',
        createdUtc: new Date().toISOString(),
        sessionId,
        clientMessageId,
        modelSettings
    }
}

// --- Chat API ---
export async function sendChat(req: ClientRequestDto) {
    // The hub method returns a lightweight ack: { sessionId, sessionName, clientMessageId }
    // Assistant reply will be delivered via MessageAdded broadcast.
    const ack = await sendChatViaHub(req)
    return ack as ChatHubAck;
}

export async function streamChat(
    req: ClientRequestDto,
    onNext: (item: any) => void,
    onComplete: () => void,
    onError: (err: any) => void
) {
    // Ensures modelSettings.prompt.stream is enabled for streaming endpoint
    const requestWithStream = {
        ...req,
        modelSettings: {
            ...req.modelSettings,
            prompt: {
                ...req.modelSettings?.prompt,
                stream: true
            }
        }
    };

    return await streamChatViaHub(requestWithStream, {
        onNext,
        onComplete,
        onError
    });
}

// --- Sessions API ---
export async function createSession(name?: string): Promise<SessionResponse> {
  const { selectedAgentRole, customInstructions } = useSettingsStore.getState();
  const agentConfig = getAgentConfigByKey(selectedAgentRole)
  const role = agentConfig?.role ?? 'Assistant'

  const requestBody: SessionRequest = {
    name: name,
    currentGhostIdentity: role,
    customInstructions: customInstructions || null,
  };
  const res = await api.post('/api/Sessions', requestBody);
  return res.data as SessionResponse;
}

export async function getSession(id: string): Promise<SessionResponse> {
    const res = await api.get(`/api/Sessions/${id}`)
    return res.data as SessionResponse;
}

export async function listSessions(skip = 0, take = 100): Promise<SessionResponse[]> {
  const res = await api.get('/api/Sessions', { params: { skip, take } })
  return res.data as SessionResponse[];
}

export async function deleteSession(id: string): Promise<void> {
  await api.delete(`/api/Sessions/${id}`)
}

/**
 * Update only the session-level system instructions.
 * Body: { systemInstructions: string | null }
 */
export async function updateSessionSystemInstructions(id: string, systemInstructions: string | null): Promise<void> {
    await api.patch(`/api/Sessions/${id}/system-instructions`, { systemInstructions });
}

export async function updateSessionMetadata(id: string, name: string, currentGhostIdentity?: string): Promise<void> {
  const requestBody: SessionRequest = { name: name, currentGhostIdentity: currentGhostIdentity };
  await api.put(`/api/Sessions/${id}`, requestBody)
}

/**
 * Change the agent role for a session. Composes the full system prompt on the server
 * and persists both the agent role and composed prompt atomically.
 */
export async function changeSessionAgent(
    id: string,
    agentRole: string,
    customInstructions?: string
): Promise<{ agentRole: string; customInstructions: string | null; systemInstructions: string | null }> {
    const res = await api.patch(`/api/Sessions/${id}/agent`, {
        agentRole,
        customInstructions: customInstructions || null
    });
    return res.data;
}

/**
 * Update custom instructions for a session. Recomposes the full system prompt
 * with the current agent role and persists both.
 */
export async function updateSessionCustomInstructions(
    id: string,
    customInstructions: string | null
): Promise<{ customInstructions: string | null; systemInstructions: string | null }> {
    const res = await api.patch(`/api/Sessions/${id}/custom-instructions`, {
        customInstructions
    });
    return res.data;
}

/**
 * Compose system prompt without persisting. Used for preview in the UI when no session exists.
 */
export async function composePrompt(
    agentRole: string,
    customInstructions?: string
): Promise<{ agentRole: string; customInstructions: string | null; systemInstructions: string | null }> {
    const res = await api.post('/api/Prompts/Compose', {
        agentRole,
        customInstructions: customInstructions || null
    });
    return res.data;
}

export async function appendMessagesToSession(sessionId: string, messages: MessageDto[]): Promise<void> {
  await api.post(`/api/Sessions/${sessionId}/messages`, messages)
}

// --- Messages API ---

export async function deleteMessage(sessionId: string, messageId: string): Promise<void> {
  await api.delete(`/api/Sessions/${sessionId}/messages/${messageId}`)
}

export async function updateMessage(sessionId: string, messageId: string, text: string): Promise<void> {
  await api.patch(`/api/Sessions/${sessionId}/messages/${messageId}`, { text })
}

// --- Librarian API ---

// DTO returned from Librarian GET /collections
export interface CollectionDto {
    id: string;
    name: string;
    externalCollectionId?: string | null;
    dimension?: number | null;
}

// DTO returned from GET /mcp/categories
export interface ToolCategoryDto {
    category: string;
    description: string;
    tools: string[];
}

// Linked collection info returned by session collection endpoints
export interface SessionCollectionLinkInfo {
    collectionId: string;
    collectionName: string;
    isWarm: boolean;
}

// Fetch list of collections from Librarian service (proxyed by server or direct)
export async function listCollections(): Promise<CollectionDto[]> {
    const res = await api.get('/api/librarian/collections'); // server-side route (LibrarianBridgeController) that proxies to Librarian
    return res.data as CollectionDto[];
}

// Fetch all linked collections for a session
export async function getLinkedCollections(sessionId: string): Promise<SessionCollectionLinkInfo[]> {
    const res = await api.get(`/api/librarian/sessions/${sessionId}/collections`);
    return res.data as SessionCollectionLinkInfo[];
}

// Link a session to a Librarian collection by collection id (GUID)
// Accept optional cached collection name so server can persist a human-friendly display name.
export async function linkSessionToCollectionById(sessionId: string, collectionId: string, cachedCollectionName?: string): Promise<void> {
    // Use the new Librarian bridge endpoint which persists the logical CollectionId and optional cached name.
    await api.put(`/api/librarian/sessions/${sessionId}/collection`, { collectionId, cachedCollectionName });
}

// Link multiple collections to a session at once
export async function linkMultipleCollections(
    sessionId: string,
    collections: Array<{ collectionId: string; isWarm: boolean }>
): Promise<void> {
    await api.post(`/api/librarian/sessions/${sessionId}/collections`, { collections });
}

// Unlink a single collection from a session
export async function unlinkCollection(sessionId: string, collectionId: string): Promise<void> {
    await api.delete(`/api/librarian/sessions/${sessionId}/collections/${collectionId}`);
}

// Update IsWarm status for a linked collection
export async function updateIsWarmStatus(
    sessionId: string,
    collectionId: string,
    isWarm: boolean
): Promise<void> {
    await api.put(`/api/librarian/sessions/${sessionId}/collections/${collectionId}/iswarm`, { isWarm });
}

// Admin seed/upload helper — posts multipart/form-data to Librarian seed endpoint via server proxy
export async function uploadToLibrarianSeed(file: File, collectionName: string, dimension: number): Promise<void> {
    const formData = new FormData();
    formData.append('file', file);
    // SeedFromFile on the Librarian expects collection name/metadata; match field names consumed by Librarian's SeedFileRequest
    formData.append('collectionName', collectionName);
    formData.append('dimension', String(dimension));

    // POST to the Librarian admin seed endpoint (server-side LibrarianController exposes SeedFromFile as a form endpoint)
    await api.post(`/api/librarian/admin/seed`, formData, {
        headers: {
            'Content-Type': 'multipart/form-data'
        }
    });
}

// --- Tools API ---
export async function getToolCategories(): Promise<ToolCategoryDto[]> {
    try {
        const res = await api.get('/mcp/categories');
        return Array.isArray(res.data) ? (res.data as ToolCategoryDto[]) : [];
    } catch (e) {
        console.warn('Failed to load tool categories', e);
        return [];
    }
}
