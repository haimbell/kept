import { afterEach, describe, expect, it } from 'vitest'
import { setProviders } from '../../composables/useProviders'
import { provider, status } from '../../test/fixtures'
import { render, text } from '../../test/render'
import SourcesHint from './SourcesHint.vue'
import SourcesStatus from './SourcesStatus.vue'

afterEach(() => setProviders([]))
const now = new Date('2026-12-03T09:00:00Z')

describe('SourcesHint', () => {
  it('is one dismissible line with the link to connect tools', async () => {
    const html = await render(SourcesHint, {})
    expect(html).toMatch(/<p class="hint" role="note"/)
    expect(text(html)).toBe('No sources connected yet: work comes in by itself once you connect your tools. Connect your tools')
    expect(html).toContain('href="/settings-connections"')
    expect(html).toMatch(/<button class="x" type="button" aria-label="Hide this hint"/)
  })

  it('speaks Hebrew', async () => {
    expect(text(await render(SourcesHint, {}, 'he'))).toContain('חיבור הכלים שלך')
  })
})

describe('SourcesStatus', () => {
  it('shows each source as an icon with a status dot; its name and state are its label, not text on the page', async () => {
    setProviders([provider()])
    const html = await render(SourcesStatus, { sources: [status(), status({ provider: 'jira', name: 'Jira', status: 'needsAttention' })], now })
    expect(text(html)).toBe('')
    expect(html).toMatch(/class="src ok"[^>]*aria-label="Gmail: Synced [^"]+ · 4 in today"/)
    expect(html).toMatch(/class="src warn"[^>]*aria-label="Jira: Sign in again · 4 in today"/)
    expect(html.match(/class="dot"/g)).toHaveLength(2)
    expect(html).toMatch(/class="src add"[^>]*aria-label="Connect more sources"/)
  })

  it('puts a sync error in the tooltip', async () => {
    const html = await render(SourcesStatus, { sources: [status({ error: 'Token expired', today: { received: 0, created: 0, linked: 0, ignored: 0, calendar: 0 } })], now })
    expect(html).toMatch(/class="src err"[^>]*title="Gmail: Last sync failed · Token expired"/)
  })
})
