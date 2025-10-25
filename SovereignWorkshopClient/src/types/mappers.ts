import type { GhostChatMessageDto, UiMessage } from './chat'

export function mapDtoToUi(m: GhostChatMessageDto): UiMessage {
  const firstText = m.contents?.find(c => !!c.text)?.text ?? ''
  const semantic = (m.semanticRole || '').toLowerCase()
  const role: UiMessage['role'] =
    semantic === 'user' ? 'user' :
    semantic === 'assistant' ? 'assistant' :
    semantic === 'tool' ? 'tool' :
    semantic === 'system' ? 'system' :
    semantic === 'developer' ? 'developer' : 'system' // Default to system

  return {
    id: m.id,
    role,
    text: firstText,
    createdAt: m.createdUtc,
    doNotSummarize: m.doNotSummarize,
    isTransient: m.isTransient,
    raw: m,
  }
}
