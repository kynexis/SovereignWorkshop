import type { MessageDto, UiMessage } from './chat'

export function mapDtoToUi(m: MessageDto): UiMessage {
  // Concatenate all textual parts in order (defensive: preserve spacing)
  const textParts = (m.contents ?? [])
      .map(c => c?.text ?? '')
      .filter(t => t.trim().length > 0);

  const combinedText = textParts.join(' ').trim();

  const semantic = (m.semanticRole || '').toLowerCase()
  const role: UiMessage['role'] =
      semantic === 'user' ? 'user' :
          semantic === 'assistant' ? 'assistant' :
              semantic === 'tool' ? 'tool' :
                  semantic === 'system' ? 'system' :
                      semantic === 'developer' ? 'developer' :
                          semantic === 'error' ? 'error' :
                              semantic === 'notification' ? 'notification' :
                                  semantic === 'diagnostics' ? 'diagnostics' : 'user' // Default to user

  return {
    id: m.id,
    role,
    text: combinedText,
    createdAt: m.createdUtc,
    doNotSummarize: m.doNotSummarize,
    isTransient: m.isTransient,
    raw: m,
  }
}

