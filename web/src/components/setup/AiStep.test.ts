import { describe, expect, it } from 'vitest'
import type { AiProvider } from '../../api/ai'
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

const provider = (over: Partial<AiProvider> = {}): AiProvider => ({
  id: 'p1', kind: 'anthropic', name: 'Anthropic (Claude)', endpoint: null, models: ['claude-opus-5-5'], keyHint: 'cccc',
  enabledFeatures: [], prices: [], enabled: true, createdAt: '2026-11-29T00:00:00Z', keyStatus: 'untested', keyCheckedAt: null, ...over,
})

describe('Key state', () => {
  it('says connected only after a test passed', async () => {
    const ok = await render(ModelCheck, { provider: provider({ keyStatus: 'ok' }) })
    expect(ok).toContain('data-key-state="ok"')
    expect(text(ok)).toContain('Anthropic (Claude) is connected · key ending cccc')
    const untested = await render(ModelCheck, { provider: provider() })
    expect(untested).toContain('data-key-state="untested"')
    expect(text(untested)).toContain('is saved · key ending cccc · not tested yet')
    expect(text(untested)).not.toContain('connected')
  })

  it('shows a refused key as an error with the likely reasons, the key page, Replace key and that AI stays off', async () => {
    const html = await render(ModelCheck, { provider: provider({ keyStatus: 'rejected' }), canSwitch: true, context: 'setup' })
    expect(html).toMatch(/class="(state bad|bad state)"[^>]*data-key-state="rejected"/)
    expect(html).toMatch(/data-key-state="rejected"[^>]*role="alert"/)
    const words = text(html)
    expect(words).toContain('Anthropic (Claude) refused this key (ending cccc)')
    expect(words).toContain('wrong or was revoked')
    expect(words).toContain('another provider')
    expect(html).toMatch(/href="https:\/\/console\.anthropic\.com\/settings\/keys"/)
    expect(html).toContain('data-replace-key')
    expect(html).toContain('data-switch')
    expect(words).toContain('You can continue: AI features stay off until a working key is added')
    expect(words).not.toContain('is connected')
  })

  it("calls an unreachable provider 'try again', not refused", async () => {
    const words = text(await render(ModelCheck, { provider: provider({ keyStatus: 'unreachable' }) }))
    expect(words).toContain("Couldn't reach Anthropic (Claude)")
    expect(words).toContain('Try again')
    expect(words).not.toContain('refused')
  })

  it('reads in Hebrew', async () => {
    expect(text(await render(ModelCheck, { provider: provider({ keyStatus: 'rejected' }) }, 'he'))).toContain('החלפת המפתח')
  })
})

