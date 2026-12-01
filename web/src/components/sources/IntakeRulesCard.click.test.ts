import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { incomingApi, type IntakeRule } from '../../api/incoming'
import { setProviders } from '../../composables/useProviders'
import { l, provider } from '../../test/fixtures'
import { mount, textOf } from '../../test/mount'
import IntakeRulesCard from './IntakeRulesCard.vue'

const flush = () => new Promise((r) => setTimeout(r, 0))
beforeEach(() => setProviders([provider({ provider: 'slack', name: l('Slack') })]))
afterEach(() => vi.restoreAllMocks())

const rule = (over: Partial<IntakeRule> = {}): IntakeRule => ({
  id: 'r1', provider: 'slack', kind: 'mention', channel: '#random', actor: null, action: 'ignore', description: '', createdAt: '2026-12-01T08:00:00Z', ...over,
})

describe('Ignored and later on Connections (clicks)', () => {
  it('lists the rules, narrowest place first, and removes one', async () => {
    vi.spyOn(incomingApi, 'rules').mockResolvedValue([rule(), rule({ id: 'r2', provider: 'gmail', kind: 'messageAwaitingReply', channel: null, actor: 'news@shop.example', action: 'later' })])
    const removed = vi.spyOn(incomingApi, 'deleteRule').mockResolvedValue(undefined)
    const m = await mount(IntakeRulesCard, {}, '/settings/connections')
    await flush()
    const text = textOf(m.root)
    expect(text).toContain('Slack mentions in #random')
    expect(text).toContain('messages waiting for a reply from news@shop.example')
    expect(text).toMatch(/Skipped.*Later/)
    await m.click(m.find('button').find((b) => textOf(b).trim() === 'Remove')!)
    await flush()
    expect(removed).toHaveBeenCalledWith('r1')
    expect(textOf(m.root)).not.toContain('#random')
  })

  it('says where rules come from when there are none', async () => {
    vi.spyOn(incomingApi, 'rules').mockResolvedValue([])
    const m = await mount(IntakeRulesCard, {}, '/settings/connections')
    await flush()
    expect(textOf(m.root)).toContain('Use Not relevant on a task to skip things like it.')
  })
})
