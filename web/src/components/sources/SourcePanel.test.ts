import { beforeEach, describe, expect, it } from 'vitest'
import { setProviders } from '../../composables/useProviders'
import { connectionState } from '../../lib/connections'
import { userInstances, type Instance } from '../../lib/gallery'
import { l, provider, status } from '../../test/fixtures'
import { render, text } from '../../test/render'
import SourcePanel from './SourcePanel.vue'

const now = new Date('2026-12-03T08:40:00Z')
const instances = (info = provider(), s: ReturnType<typeof status> | null = status()) => userInstances({ info, status: s, state: connectionState(s) })

beforeEach(() => setProviders([provider()]))

describe('SourcePanel', () => {
  it('shows a connected source’s instance with its chip, last sync, today’s counts, sync and disconnect, and what it reads and never does', async () => {
    const html = await render(SourcePanel, { info: provider(), instances: instances(), now })
    const t = text(html)
    expect(html).toContain('data-state="connected"')
    expect(html).toMatch(/class="(?:chip ok|ok chip)"/)
    expect(t).toContain('maya@halden.example')
    expect(t).toContain('Connected')
    expect(t).toMatch(/Last sync 4 min/)
    expect(t).toContain('Today: 4 in, 3 on your plan')
    expect(t).toContain('Sync now')
    expect(t).toContain('Disconnect')
    expect(t).toContain('What Kept reads Sender, subject and time of threads from clients')
    expect(t).toContain('What Kept never does Store message bodies')
    expect(t).not.toContain('Review and connect')
    expect(t).not.toContain('Add another')
  })

  it('shows the last error', async () => {
    const t = text(await render(SourcePanel, { info: provider(), instances: instances(provider(), status({ error: 'invalid_grant' })), now }))
    expect(t).toContain('Sync failed')
    expect(t).toContain('Last error: invalid_grant')
  })

  it('asks to sign in again when the connection needs attention, through consent', async () => {
    const html = await render(SourcePanel, { info: provider(), instances: instances(provider(), status({ status: 'needsAttention' })), now })
    expect(text(html)).toContain('Its sign-in expired')
    expect(html).toMatch(/href="\/settings-consent\?provider=gmail"[^>]*>\s*Reconnect/)
    expect(text(html)).not.toContain('Sync now')
  })

  it('sends a source that needs consent through the consent step', async () => {
    const html = await render(SourcePanel, { info: provider(), instances: [], now, note: 'Connecting is your choice.' })
    expect(text(html)).toContain('Connecting is your choice.')
    expect(html).toMatch(/href="\/settings-consent\?provider=gmail"[^>]*>\s*Review and connect/)
    expect(text(html)).not.toContain('Disconnect')
  })

  it('offers a plain Connect without consent, and says so when the admin has not set up its app', async () => {
    const calendar = provider({ provider: 'google-calendar', name: l('Google Calendar'), icon: 'calendar', needsConsent: false })
    expect(text(await render(SourcePanel, { info: calendar, instances: [], now }))).toMatch(/Connect What Kept reads/)
    const slack = provider({ provider: 'slack', name: l('Slack'), icon: 'chat', appConfigured: false })
    expect(text(await render(SourcePanel, { info: slack, instances: [], now, appName: 'Slack app' }))).toContain('your admin hasn\'t set up the Slack app')
    const asAdmin = text(await render(SourcePanel, { info: slack, instances: [], now, appName: 'Slack app', canSetUp: true }))
    expect(asAdmin).toContain('Set up the Slack app')
    expect(asAdmin).not.toContain('your admin')
  })

  it('lists every instance and offers Add another where the provider allows several', async () => {
    const shared = provider({ provider: 'gmail-shared', name: l('Shared inbox'), icon: 'inbox', scope: 'org', needsConsent: false, multiple: true })
    const two: Instance[] = [
      { id: 'a', name: 'support@halden.example', state: 'connected', lastSyncAt: '2026-12-03T08:36:00Z', error: null },
      { id: 'b', name: 'billing@halden.example', state: 'error', lastSyncAt: null, error: 'quota' },
    ]
    const html = await render(SourcePanel, { info: shared, instances: two, now })
    const t = text(html)
    expect(t).toContain('support@halden.example')
    expect(t).toContain('billing@halden.example')
    expect(t).toContain('Last error: quota')
    expect(html.match(/Sync now/g)).toHaveLength(2)
    expect(t).toContain('Add another')
    // One instance of a single-instance source: no Add another.
    expect(text(await render(SourcePanel, { info: { ...shared, multiple: false }, instances: two.slice(0, 1), now }))).not.toContain('Add another')
  })

  it('shows each Google account with its label and Private switch, reconnects that account, and offers another account', async () => {
    const zero = { received: 0, created: 0, linked: 0, ignored: 0, calendar: 0 }
    const s = status({
      accounts: [
        { connectionId: 'w', displayName: 'maya@halden.example', label: 'Work', private: false, status: 'active', lastSyncAt: '2026-12-03T08:36:00Z', error: null, today: zero },
        { connectionId: 'p', displayName: 'maya@gmail.com', label: 'Personal', private: true, status: 'needsAttention', lastSyncAt: null, error: 'reconnect', today: zero },
      ],
    })
    const info = provider({ multiple: true })
    const html = await render(SourcePanel, { info, instances: instances(info, s), now })
    const t = text(html)
    expect(t).toContain('Work maya@halden.example')
    expect(t).toContain('Personal maya@gmail.com Private')
    expect(t).toContain('Google ended Kept\'s access to maya@gmail.com')
    expect(t).toContain('Only you see what comes from this account')
    expect(t).not.toContain('Last error: reconnect')
    expect(html).toMatch(/type="checkbox"[^>]*checked/)
    // Reconnect goes through consent, for that account; Add another account opens Google's chooser.
    expect(html).toMatch(/href="\/settings-consent\?provider=gmail&amp;account=maya(?:%40|@)gmail.com"[^>]*>\s*Reconnect maya@gmail.com/)
    expect(html).toMatch(/href="\/settings-consent\?provider=gmail&amp;another=1"[^>]*>\s*Add another account/)
    expect(html.match(/Sync now/g)).toHaveLength(1)
  })

  it('renders in Hebrew from the catalog’s Hebrew text', async () => {
    const t = text(await render(SourcePanel, { info: provider(), instances: instances(), now }, 'he'))
    expect(t).toContain('Read-only · client threads only (he)')
    expect(t).toContain('מחובר')
  })

  it('badges a sample instance, and offers to remove the sample one when the real one is beside it', async () => {
    const sample = text(await render(SourcePanel, { info: provider(), instances: instances(provider(), status({ sample: true, displayName: 'Sample mailbox' })), now }))
    expect(sample).toContain('Sample mailbox Sample')
    const beside = text(await render(SourcePanel, { info: provider(), instances: instances(), now, sampleBeside: true }))
    expect(beside).toContain('You connected your real Gmail')
    expect(beside).toContain('Remove the sample Gmail')
    expect(text(await render(SourcePanel, { info: provider(), instances: instances(), now }))).not.toContain('Remove the sample')
  })
})
