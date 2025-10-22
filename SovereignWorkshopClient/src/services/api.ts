import axios from 'axios'
import type { CreateMessageRequest, GhostChatMessageDto } from '../types/chat'

const baseURL = import.meta.env.VITE_API_BASE_URL || ''

export const api = axios.create({ baseURL, withCredentials: false })

// Types for Sessions API
export interface SessionData {
  messages: GhostChatMessageDto[]
  genesisBlockContent?: string
  genesisBlockFileName?: string
  currentGhostIdentity?: string
  temperature?: number
  topP?: number
  selectedModel?: string
}

export interface SessionDataDto {
  id: string
  name: string
  createdUtc: string
  updatedUtc?: string
  sessionData: SessionData
}

export interface SessionSummaryDto {
  id: string
  name: string
  createdUtc: string
}
// Include optional clientMessageId so the server can echo/propagate it in responses/broadcasts.
export function buildCreateMessageRequest(text: string, attachmentBookmarks?: string[], sessionId?: string, clientMessageId?: string): CreateMessageRequest {
    return {
        contents: [{ text }],
        semanticRole: 'User',
        isForModel: true,
        isTransient: false,
        attachmentBookmarks,
        sessionId,
        clientMessageId, // Optional correlation id from the client
    }
}

export async function sendChat(req: CreateMessageRequest) {
    const res = await api.post('/api/Chat', req, { params: { sessionId: req.sessionId } }) // Pass sessionId as query param
    return res.data as { reply: string; sessionId: string; clientMessageId?: string } // Return sessionId from backend and echoed clientMessageId
}

export async function uploadAttachment(file: File) {
  const form = new FormData()
  form.append('file', file)
  const res = await api.post('/api/Attachments', form, {
    headers: { 'Content-Type': 'multipart/form-data' },
  })
  return res.data as { Id: string; FileName: string; Size: number; ContentType: string; DownloadUrl?: string }
}

export async function listMessages(skip = 0, take = 100) {
  const res = await api.get('/api/Messages', { params: { skip, take } })
  return res.data
}

// Sessions API calls
export async function createSession(name?: string): Promise<SessionSummaryDto> {
  const res = await api.post('/api/Sessions', {}, { params: { name } })
  return res.data as SessionSummaryDto
}

export async function getSession(id: string): Promise<SessionDataDto> {
  const res = await api.get(`/api/Sessions/${id}`)
  return res.data as SessionDataDto
}

export async function listSessions(skip = 0, take = 100): Promise<SessionSummaryDto[]> {
  const res = await api.get('/api/Sessions', { params: { skip, take } })
  return res.data as SessionSummaryDto[]
}

export async function deleteSession(id: string): Promise<void> {
  await api.delete(`/api/Sessions/${id}`)
}

export async function updateSessionMetadata(id: string, name: string): Promise<void> {
  await api.put(`/api/Sessions/${id}`, { name })
}

export async function appendMessagesToSession(sessionId: string, messages: GhostChatMessageDto[]): Promise<void> {
  await api.post(`/api/Sessions/${sessionId}/messages`, messages)
}
