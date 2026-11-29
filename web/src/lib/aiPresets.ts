import { aiFeatures, type AiProvider, type AiProviderKind } from '../api/ai'

/**
 * The AI providers the wizard and Settings offer by name. xAI Grok and Google Gemini are presets over the
 * OpenAI-compatible kind with the vendor's endpoint filled in: the server needs no more than the endpoint to call
 * them (chat completions and the model listing), so they aren't kinds of their own.
 */
export type AiPresetId = 'anthropic' | 'openAi' | 'grok' | 'gemini' | 'openAiCompatible'

export interface AiPreset {
  id: AiPresetId
  kind: AiProviderKind
  /** Fixed for a named vendor; null means the vendor's default (Anthropic, OpenAI) or the admin's own (compatible). */
  endpoint: string | null
  /** Where to create a key; null for a self-hosted endpoint. */
  keyUrl: string | null
  /** Self-hosted endpoints may need no key. */
  needsKey: boolean
}

export const aiPresets: readonly AiPreset[] = [
  { id: 'anthropic', kind: 'anthropic', endpoint: null, keyUrl: 'https://console.anthropic.com/settings/keys', needsKey: true },
  { id: 'openAi', kind: 'openAi', endpoint: null, keyUrl: 'https://platform.openai.com/api-keys', needsKey: true },
  { id: 'grok', kind: 'openAiCompatible', endpoint: 'https://api.x.ai/v1', keyUrl: 'https://console.x.ai', needsKey: true },
  { id: 'gemini', kind: 'openAiCompatible', endpoint: 'https://generativelanguage.googleapis.com/v1beta/openai/', keyUrl: 'https://aistudio.google.com/apikey', needsKey: true },
  { id: 'openAiCompatible', kind: 'openAiCompatible', endpoint: null, keyUrl: null, needsKey: false },
]

export const preset = (id: AiPresetId): AiPreset => aiPresets.find((p) => p.id === id) ?? aiPresets[0]!

const host = (url: string | null) => {
  try {
    return url ? new URL(url).host : null
  } catch {
    return null
  }
}

/** Which preset a saved provider came from, by kind and endpoint host. */
export function presetOf(provider: Pick<AiProvider, 'kind' | 'endpoint'>): AiPresetId {
  if (provider.kind !== 'openAiCompatible') return provider.kind
  const named = aiPresets.find((p) => p.endpoint && host(p.endpoint) === host(provider.endpoint))
  return named?.id ?? 'openAiCompatible'
}

/**
 * The features a new provider serves by default: all but search embeddings, which need an embedding model rather
 * than the chat model picked here (an admin turns them on in Settings with one).
 */
export const defaultFeatures = (): string[] => aiFeatures.filter((f) => f !== 'embedding')

/**
 * The model to preselect after "Test key": the provider's current default (Anthropic starts with the current Opus),
 * else the first one the vendor listed. Null when there's neither.
 */
export const preselect = (current: string[], listed: string[]): string | null => current[0] ?? listed[0] ?? null

/** The picker's options: what the vendor listed, with the current default first when the vendor didn't list it. */
export const modelOptions = (current: string[], listed: string[]): string[] =>
  current[0] && !listed.includes(current[0]) ? [current[0], ...listed] : listed

/** The provider's models with the chosen one first, which makes it the default; the server keeps up to 20. */
export const withDefault = (models: string[], chosen: string): string[] => [chosen, ...models.filter((m) => m !== chosen)].slice(0, 20)

/** A comma-separated list as typed, for the free-text fallback. */
export const parseModels = (text: string): string[] => [...new Set(text.split(',').map((m) => m.trim()).filter(Boolean))]
