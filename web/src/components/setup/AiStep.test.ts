import { describe, expect, it } from 'vitest'
import { render, text } from '../../test/render'
import ModelCheck from '../ai/ModelCheck.vue'
import AiStep from './AiStep.vue'

describe('AI step', () => {
  it('offers Anthropic first and preselected, then OpenAI, Grok, Gemini and any compatible endpoint', async () => {
    const html = await render(AiStep, {})
    expect([...html.matchAll(/data-preset="([^"]+)"/g)].map((m) => m[1])).toEqual(['anthropic', 'openAi', 'grok', 'gemini', 'openAiCompatible'])
    expect(text(html)).toContain('xAI (Grok)')
    expect(text(html)).toContain('Google Gemini')
    expect(html).toMatch(/class="on pill"[^>]*data-preset="anthropic"|class="pill on"[^>]*data-preset="anthropic"/)
  })

  it('links to where the key is made, and asks for no model before the key is tested', async () => {
    const html = await render(AiStep, {})
    expect(html).toMatch(/href="https:\/\/console\.anthropic\.com\/settings\/keys" target="_blank" rel="noopener noreferrer"/)
    expect(text(html)).toContain('Starts with sk-ant-. Create one in the Claude Console')
    expect(html).not.toContain('name="models"')
    expect(html).not.toContain('name="model"')
    expect(text(html)).toContain('Test key')
  })

  it('reads in Hebrew', async () => {
    expect(text(await render(AiStep, {}, 'he'))).toContain('בדיקת המפתח')
  })
})

describe('Model check', () => {
  it('shows only the test button until the key is tested', async () => {
    const html = await render(ModelCheck, { provider: null, disabled: true })
    expect(text(html)).toBe('Test key')
    expect(html).toContain('disabled')
  })
})
