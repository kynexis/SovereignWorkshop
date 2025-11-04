import axios from 'axios'
import type { ClientRequestDto, MessageDto, ClientAttachment, MessageContentPartDto, SessionRequest, SessionResponse, ClientModelSettings } from '../types/chat'
import { useSettingsStore } from '../store/settingsStore'
import { useGeminiStore } from '../store/geminiStore'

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
        },
        tools: {
            useGoogleSearch: g.useGoogleSearch,
            useCodeExecution: g.useCodeExecution,
            useGrounding: g.useGrounding,
            useUrlContext: g.useUrlContext,
            useComputerUse: g.useComputerUse,
            useFileSearch: g.useFileSearch
        },
        minRelevanceScore: s.minRelevanceScore,

        contextSynthesis: {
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
        isForModel: role === 'user' || role === 'assistant' || role === 'tool',
        isTransient: role === 'system' || role === 'developer' || role === 'tool',
        doNotSummarize: role === 'system' || role === 'developer' || role === 'tool',
        createdUtc: new Date().toISOString(),
        sessionId,
        clientMessageId,
        modelSettings
    }
}

export async function sendChat(req: ClientRequestDto) {
    // Remove the redundant sessionId from query parameters, as it's already in the request body.
    const res = await api.post('/api/Chat', req)
    return res.data as { reply: string; sessionId: string; sessionName: string; clientMessageId?: string } // Return sessionId from backend and echoed clientMessageId
}

export async function listMessages(skip = 0, take = 100) {
  const res = await api.get('/api/Messages', { params: { skip, take } })
  return res.data
}

// Sessions API calls
export async function createSession(name?: string): Promise<SessionResponse> { // Changed return type
  const { currentGhostIdentity, activeModelName, settingsLoaded, availableGhostIdentities } = useSettingsStore.getState();

  const defaultGhost = availableGhostIdentities[0] || 'The Ghost';
  const defaultModel = 'Loading Model...'; // Or a more appropriate default

  const requestBody: SessionRequest = {
    name: name,
    currentGhostIdentity: settingsLoaded ? currentGhostIdentity : defaultGhost,
  }; // Create the request body
  const res = await api.post('/api/Sessions', requestBody); // Send the request body
  return res.data as SessionResponse; // Changed return type
}

export async function getSession(id: string): Promise<SessionResponse> {
    const res = await api.get(`/api/Sessions/${id}`);
    const session = res.data as SessionResponse;

    // Defensive: ensure messages are ordered by createdUtc ascending before returning to store/UI.
    if (session?.messages && Array.isArray(session.messages)) {
        session.messages.sort((a, b) => {
            const ta = Date.parse(a.createdUtc || '') || 0;
            const tb = Date.parse(b.createdUtc || '') || 0;
            return ta - tb;
        });
    }

    return session;
}

export async function listSessions(skip = 0, take = 100): Promise<SessionResponse[]> { // Changed return type
  const res = await api.get('/api/Sessions', { params: { skip, take } })
  return res.data as SessionResponse[] // Changed return type
}

export async function deleteSession(id: string): Promise<void> {
  await api.delete(`/api/Sessions/${id}`)
}

export async function updateSessionMetadata(id: string, name: string, currentGhostIdentity?: string): Promise<void> {
  const requestBody: SessionRequest = { name: name, currentGhostIdentity: currentGhostIdentity }; // Create the request body
  await api.put(`/api/Sessions/${id}`, requestBody) // Send the request body
}

export async function appendMessagesToSession(sessionId: string, messages: MessageDto[]): Promise<void> {
  await api.post(`/api/Sessions/${sessionId}/messages`, messages)
}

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

export async function getLlmSettings(): Promise<{ UseLocalLLM: boolean; LocalLLMModelName?: string; UseGemini: boolean; GeminiModelName?: string; ActiveModelName: string }> {
    const res = await api.get('/api/diagnostics/llm-settings');
    return res.data;
}
