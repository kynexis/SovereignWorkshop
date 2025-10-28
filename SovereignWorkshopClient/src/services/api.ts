import axios from 'axios'
import type { CreateMessageRequest, GhostChatMessageDto, ClientAttachment, ChatMessageContentPartDto, SessionRequestDto, SessionResponseDto, AttachmentMetadata } from '../types/chat' // Update imports
import { useSettingsStore } from '../store/settingsStore'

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
): Promise<CreateMessageRequest> {
    const contents: ChatMessageContentPartDto[] = [{ text }]

    for (const attachment of attachments) {
        const base64 = await fileToBase64(attachment.file)
        contents.push({
            dataUri: base64,
            mediaType: attachment.type,
            text: attachment.file.name // Add the original filename here
        })
    }

    const role = semanticRole.toLowerCase();

    const { temperature, topP, topK, presencePenalty, frequencyPenalty, minRelevanceScore, useGoogleSearch, useCodeExecution, useGrounding, selectedModel, useUrlContext, useComputerUse, useFileSearch } = useSettingsStore.getState();

    return {
        contents: contents,
        semanticRole: semanticRole,
        isForModel: role === 'user' || role === 'assistant' || role === 'tool',
        isTransient: role === 'system' || role === 'developer' || role === 'tool',
        doNotSummarize: role === 'system' || role === 'developer' || role === 'tool',
        createdUtc: new Date().toISOString(),
        sessionId: sessionId,
        clientMessageId: clientMessageId,
        temperature,
        topP,
        topK,
        presencePenalty,
        frequencyPenalty,
        minRelevanceScore,
        useGoogleSearch,
        useCodeExecution,
        useGrounding,
        selectedModel,
        useUrlContext,
        useComputerUse,
        useFileSearch,
    }
}

export async function sendChat(req: CreateMessageRequest) {
    // Remove the redundant sessionId from query parameters, as it's already in the request body.
    const res = await api.post('/api/Chat', req)
    return res.data as { reply: string; sessionId: string; sessionName: string; clientMessageId?: string } // Return sessionId from backend and echoed clientMessageId
}

export async function listMessages(skip = 0, take = 100) {
  const res = await api.get('/api/Messages', { params: { skip, take } })
  return res.data
}

// Sessions API calls
export async function createSession(name?: string): Promise<SessionResponseDto> { // Changed return type
  const requestBody: SessionRequestDto = { name: name }; // Create the request body
  const res = await api.post('/api/Sessions', requestBody); // Send the request body
  return res.data as SessionResponseDto; // Changed return type
}

export async function getSession(id: string): Promise<SessionResponseDto> { // Changed return type
  const res = await api.get(`/api/Sessions/${id}`)
  return res.data as SessionResponseDto // Changed return type
}

export async function listSessions(skip = 0, take = 100): Promise<SessionResponseDto[]> { // Changed return type
  const res = await api.get('/api/Sessions', { params: { skip, take } })
  return res.data as SessionResponseDto[] // Changed return type
}

export async function deleteSession(id: string): Promise<void> {
  await api.delete(`/api/Sessions/${id}`)
}

export async function updateSessionMetadata(id: string, name: string): Promise<void> {
  const requestBody: SessionRequestDto = { name: name }; // Create the request body
  await api.put(`/api/Sessions/${id}`, requestBody) // Send the request body
}

export async function appendMessagesToSession(sessionId: string, messages: GhostChatMessageDto[]): Promise<void> {
  await api.post(`/api/Sessions/${sessionId}/messages`, messages)
}

export async function uploadCodex(collectionName: string, file: File): Promise<void> {
    const formData = new FormData();
    formData.append('file', file);
    formData.append('collectionName', collectionName);
    formData.append('dimension', '512'); // ensure dimension is sent (required by Chroma)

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
