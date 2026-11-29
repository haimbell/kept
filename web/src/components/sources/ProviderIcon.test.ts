import { describe, expect, it } from 'vitest'
import { render } from '../../test/render'
import { brandKeys, brandOf } from './brands'
import ProviderIcon from './ProviderIcon.vue'

describe('ProviderIcon', () => {
  it('draws a provider key as its brand mark on a tinted tile', async () => {
    const html = await render(ProviderIcon, { provider: 'gmail' })
    expect(html).toContain('data-brand="gmail"')
    expect(html).toContain('fill="#EA4335"')
    expect(html).toContain('--tile:#FCE8E6')
    expect(html).not.toContain('stroke="currentColor"')
  })

  it('knows app keys and aliases, and draws Slack in its four colours', async () => {
    expect(brandOf('google')?.key).toBe('google')
    expect(brandOf('atlassian')?.key).toBe('atlassian')
    expect(brandOf('gmail-shared')?.key).toBe('gmail')
    expect(brandOf('Claude')?.key).toBe('anthropic')
    const html = await render(ProviderIcon, { provider: 'slack', size: 'lg' })
    expect(html).toContain('class="pi lg"')
    for (const fill of ['#E01E5A', '#36C5F0', '#2EB67D', '#ECB22E']) expect(html).toContain(`fill="${fill}"`)
  })

  it('has a mark for every app the setup screens name', () => {
    for (const key of ['google-calendar', 'gmail', 'google', 'slack', 'confluence', 'atlassian', 'twenty', 'github', 'jira', 'anthropic', 'openai', 'mcp'])
      expect(brandKeys).toContain(key)
  })

  it('falls back to the icon, tinted, for a provider without a mark', async () => {
    const html = await render(ProviderIcon, { provider: 'zendesk', icon: 'ticket' })
    expect(html).not.toContain('data-brand')
    expect(html).toContain('data-icon="ticket"')
    expect(html).toContain('stroke="currentColor"')
    expect(html).toContain('--mark:#0052CC')
  })

  it('falls back to a link for an unknown key with no icon, and keeps icon-only calls working', async () => {
    expect(await render(ProviderIcon, { provider: 'nope' })).toContain('data-icon="link"')
    expect(await render(ProviderIcon, { provider: 'webhook' })).toContain('data-icon="webhook"')
    const plain = await render(ProviderIcon, { icon: 'key' })
    expect(plain).toContain('data-icon="key"')
    expect(plain).toContain('class="pi md"')
  })
})
