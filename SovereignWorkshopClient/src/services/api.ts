import axios from 'axios'
import type {
    ClientRequestDto,
    MessageDto,
    ClientAttachment,
    MessageContentPartDto,
    SessionRequest,
    SessionResponse,
    ClientModelSettings,
    ChatHubAck
} from '../types/chat'
import { useSettingsStore } from '../store/settingsStore'
import { useGeminiStore } from '../store/geminiStore'
import {sendChatViaHub} from "./hub";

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

    for (const attachment of attachments) {
        const base64 = await fileToBase64(attachment.file)
        contents.push({
            dataUri: base64,
            mediaType: attachment.type,
            text: attachment.file.name
        })
    }

    const role = semanticRole.toLowerCase();

    // Gather settings from stores
    const s = useSettingsStore.getState();
    const g = useGeminiStore.getState();

    const modelSettings: ClientModelSettings = {
        prompt: {
            temperature: s.temperature,
            topP: s.topP,
            topK: s.topK,
            presencePenalty: s.presencePenalty,
            frequencyPenalty: s.frequencyPenalty,
            maxTokens: s.chatMaxTokens ?? 2048,
            stream: s.streamingMode ?? false,
            reasoningEffort: (s as any).reasoningEffort ?? undefined,
        },
        tools: {
            useGoogleSearch: g.useGoogleSearch,
            useCodeExecution: g.useCodeExecution,
            useGrounding: g.useGrounding,
            useUrlContext: g.useUrlContext,
            useComputerUse: g.useComputerUse,
            useFileSearch: g.useFileSearch
        },
        contextSynthesis: {
            minRelevanceScore: s.minRelevanceScore,
            temperature: s.contextSynthesisTemperature ?? undefined,
            maxOutputTokens: s.contextSynthesisMaxOutputTokens ?? undefined,
            injectedContextTokenBudget: s.contextSynthesisInjectedBudget ?? undefined,
            preferKernel: s.contextSynthesisPreferKernel ?? undefined,
            style: s.contextSynthesisStyle ?? undefined
        }

    };

    return {
        contents,
        semanticRole,
        ghostIdentity: s.currentGhostIdentity,
        systemInstructions: s.systemInstructions,
        isForModel: role === 'user' || role === 'assistant' || role === 'system' || role ==='developer' || role === 'tool',
        doNotSummarize: role === 'system' || role === 'developer' || role === 'error' || role === 'tool' || role === 'notification' || role === 'diagnostics',
        isTransient: role === 'system' || role === 'developer' || role === 'diagnostics',
        createdUtc: new Date().toISOString(),
        sessionId,
        clientMessageId,
        modelSettings
    }
}

export async function sendChat(req: ClientRequestDto) {
    // The hub method returns a lightweight ack: { sessionId, sessionName, clientMessageId }
    // Assistant reply will be delivered via MessageAdded broadcast.
    const ack = await sendChatViaHub(req)
    return ack as ChatHubAck;
}

// Sessions API calls
export async function createSession(name?: string): Promise<SessionResponse> {
  const { currentGhostIdentity, activeModelName, settingsLoaded, availableGhostIdentities } = useSettingsStore.getState();

  const defaultGhost = availableGhostIdentities[0] || 'The Ghost';

  const requestBody: SessionRequest = {
    name: name,
    currentGhostIdentity: settingsLoaded ? currentGhostIdentity : defaultGhost,
  }; // Create the request body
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

export async function appendMessagesToSession(sessionId: string, messages: MessageDto[]): Promise<void> {
  await api.post(`/api/Sessions/${sessionId}/messages`, messages)
}

// TODO: Remove, Obsolete API
export async function uploadCodex(file: File, collectionName: string, dimension: number): Promise<void> {
    const formData = new FormData();
    formData.append('file', file);
    formData.append('collectionName', collectionName);
    formData.append('dimension', String(dimension)); // ensure dimension is sent (required by Chroma)

    await api.post(`/api/codex/upload`, formData, {
        headers: {
            'Content-Type': 'multipart/form-data'
        }
    });
}

// New helper: use Librarian admin/seed endpoint for uploads (admin/seed)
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

export async function getCodex(sessionId: string): Promise<{ id: string; fileName: string; originalContent: string; importedUtc: string; updatedUtc: string } | null> {
  const res = await api.get(`/api/Codex/${sessionId}`);
  return res.data;
}

export async function listCodexCollections(): Promise<string[]> {
    const res = await api.get('/api/diagnostics/codex-collections');
    return res.data as string[];
}

export async function linkSessionToCollection(sessionId: string, collectionName: string): Promise<void> {
    await api.put(`/api/diagnostics/sessions/${sessionId}/collection`, { collectionName });
}

export async function getLlmSettings(): Promise<{ UseLocalLLM: boolean; UseGemini: boolean; GeminiModelName?: string; ActiveModelName: string }> {
    const res = await api.get('/api/diagnostics/llm-settings');
    return res.data;
}
