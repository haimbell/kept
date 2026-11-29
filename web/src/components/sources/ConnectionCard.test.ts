import { beforeEach, describe, expect, it } from 'vitest'
import { setProviders } from '../../composables/useProviders'
import { connectionState } from '../../lib/connections'
import { provider, status } from '../../test/fixtures'
import { render, text } from '../../test/render'
import ConnectionCard from './ConnectionCard.vue'

const now = new Date('2026-12-03T08:40:00Z')
const row = (info = provider(), s: ReturnType<typeof status> | null = status()) => ({ info, status: s, state: connectionState(s) })

beforeEach(() => setProviders([provider()]))

describe('ConnectionCard', () => {
  it('shows a connected source with its chip, last sync, today’s counts and sync and disconnect', async () => {
    const html = await render(ConnectionCard, { row: row(), now })
    const t = text(html)
    expect(html).toContain('data-state="connected"')
    expect(html).toMatch(/class="(?:chip state ok|ok chip state)"/)
    expect(t).toContain('Gmail')
    expect(t).toContain('Connected')
    expect(t).toMatch(/Last sync 4 min/)
    expect(t).toContain('maya@halden.example')
    expect(t).toContain('Today: 4 in, 3 on your plan')
    expect(t).toContain('Sync now')
    expect(t).toContain('Disconnect')
    expect(t).not.toContain('Review and connect')
  })

  it('shows the last error', async () => {
    const t = text(await render(ConnectionCard, { row: row(provider(), status({ error: 'invalid_grant' })), now }))
    expect(t).toContain('Sync failed')
    expect(t).toContain('Last error: invalid_grant')
  })

  it('asks to sign in again when the connection needs attention', async () => {
    const html = await render(ConnectionCard, { row: row(provider(), status({ status: 'needsAttention' })), now })
    expect(text(html)).toContain('Sign in again')
    expect(text(html)).toContain('Reconnect')
    expect(text(html)).not.toContain('Sync now')
  })

  it('sends a source that needs consent through the consent step', async () => {
    const html = await render(ConnectionCard, { row: row(provider(), status({ connected: false, connectionId: null })), now, note: 'Connecting is your choice.' })
    expect(html).toContain('data-state="notConnected"')
    expect(text(html)).toContain('Not connected')
    expect(text(html)).toContain('Connecting is your choice.')
    expect(html).toMatch(/href="\/settings-consent\?provider=gmail"[^>]*>\s*Review and connect/)
    expect(text(html)).not.toContain('Disconnect')
  })

  it('offers a plain Connect for a source without consent, and says so when the admin has not set up its app', async () => {
    const calendar = provider({ provider: 'google-calendar', name: { en: 'Google Calendar', he: 'יומן Google' }, icon: 'calendar', needsConsent: false })
    expect(text(await render(ConnectionCard, { row: row(calendar, null), now }))).toMatch(/Connect$/)
    const slack = provider({ provider: 'slack', name: { en: 'Slack', he: 'Slack' }, icon: 'chat', appConfigured: false })
    expect(text(await render(ConnectionCard, { row: row(slack, null), now, appName: 'Slack app' }))).toContain('your admin hasn\'t set up the Slack app')
    const asAdmin = text(await render(ConnectionCard, { row: row(slack, null), now, appName: 'Slack app', canSetUp: true }))
    expect(asAdmin).toContain('Set up the Slack app')
    expect(asAdmin).not.toContain('your admin')
  })

  it('renders in Hebrew from the catalog’s Hebrew text', async () => {
    const t = text(await render(ConnectionCard, { row: row(), now }, 'he'))
    expect(t).toContain('Gmail (he)')
    expect(t).toContain('מחובר')
  })
})
