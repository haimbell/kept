import { describe, expect, it } from 'vitest'
import { aiPresets, defaultFeatures, modelOptions, parseModels, preset, presetOf, preselect, withDefault } from './aiPresets'

describe('AI presets', () => {
  it('offers Grok and Gemini as OpenAI-compatible endpoints with a key link, not as kinds of their own', () => {
    expect(aiPresets.map((p) => p.id)).toEqual(['anthropic', 'openAi', 'grok', 'gemini', 'openAiCompatible'])
    expect(preset('grok')).toMatchObject({ kind: 'openAiCompatible', endpoint: 'https://api.x.ai/v1', keyUrl: 'https://console.x.ai', needsKey: true })
    expect(preset('gemini')).toMatchObject({
      kind: 'openAiCompatible', endpoint: 'https://generativelanguage.googleapis.com/v1beta/openai/', keyUrl: 'https://aistudio.google.com/apikey',
    })
    expect(aiPresets.filter((p) => p.id !== 'openAiCompatible').every((p) => p.keyUrl?.startsWith('https://'))).toBe(true)
    expect(preset('openAiCompatible').needsKey).toBe(false)
  })

  it('recognises a saved provider by its endpoint host', () => {
    expect(presetOf({ kind: 'openAiCompatible', endpoint: 'https://api.x.ai/v1/' })).toBe('grok')
    expect(presetOf({ kind: 'openAiCompatible', endpoint: 'https://generativelanguage.googleapis.com/v1beta/openai/' })).toBe('gemini')
    expect(presetOf({ kind: 'openAiCompatible', endpoint: 'http://ollama:11434/v1' })).toBe('openAiCompatible')
    expect(presetOf({ kind: 'openAiCompatible', endpoint: 'not a url' })).toBe('openAiCompatible')
    expect(presetOf({ kind: 'anthropic', endpoint: null })).toBe('anthropic')
  })

  it("leaves search embeddings off by default: the chat model picked here can't embed", () => {
    expect(defaultFeatures()).not.toContain('embedding')
    expect(defaultFeatures()).toContain('intake')
  })
})

describe('model picking', () => {
  it("keeps the provider's default (the current Opus for Anthropic), else the first listed", () => {
    expect(preselect(['claude-opus-5-5', 'claude-haiku-5-5'], ['claude-sonnet-5-5', 'claude-opus-5-5'])).toBe('claude-opus-5-5')
    expect(preselect([], ['grok-4', 'grok-4-fast'])).toBe('grok-4')
    expect(preselect([], [])).toBeNull()
  })

  it("offers the current default even when the vendor didn't list it", () => {
    expect(modelOptions(['claude-opus-5-5'], ['claude-sonnet-5-5'])).toEqual(['claude-opus-5-5', 'claude-sonnet-5-5'])
    expect(modelOptions(['grok-4'], ['grok-3', 'grok-4'])).toEqual(['grok-3', 'grok-4'])
  })

  it('makes the chosen model the default by putting it first, keeping the rest', () => {
    expect(withDefault(['claude-opus-5-5', 'claude-sonnet-5-5', 'claude-haiku-5-5'], 'claude-haiku-5-5')).toEqual(['claude-haiku-5-5', 'claude-opus-5-5', 'claude-sonnet-5-5'])
    expect(withDefault([], 'gemini-2.5-flash')).toEqual(['gemini-2.5-flash'])
    expect(withDefault(Array.from({ length: 25 }, (_, i) => `m${i}`), 'x')).toHaveLength(20)
  })

  it('reads the typed fallback as a de-duplicated comma list', () => {
    expect(parseModels(' llama3.3, qwen3 ,,llama3.3 ')).toEqual(['llama3.3', 'qwen3'])
  })
})
