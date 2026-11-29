import { describe, expect, it } from 'vitest'
import type { ClientsCrm } from '../../api/clients'
import { render, text } from '../../test/render'
import CrmStatus from './CrmStatus.vue'
import NoCrm from './NoCrm.vue'

const now = new Date('2026-12-07T09:03:00Z')
const crm = (over: Partial<ClientsCrm> = {}): ClientsCrm => ({
  connected: true,
  connectionId: 'conn-1',
  provider: 'twenty',
  tierField: 'tier',
  tierFieldDetected: false,
  lastSyncedAt: '2026-12-07T09:00:00Z',
  lastError: null,
  companies: 30,
  ...over,
})
const props = (c: ClientsCrm) => ({ crm: c, provider: 'Twenty', syncing: false, now })

describe('CRM sync status', () => {
  it('is one quiet line: what came in, the tier field, when it synced, and Sync now', async () => {
    const out = text(await render(CrmStatus, props(crm())))
    expect(out).toBe('30 companies from Twenty · tier field tier · Synced 3 min. ago · Sync now')
    expect(text(await render(CrmStatus, props(crm({ tierField: 'clientTier', tierFieldDetected: true }))))).toContain('tier field clientTier (found automatically)')
  })

  it('says the first sync is running instead of asking anyone to fetch', async () => {
    const out = text(await render(CrmStatus, props(crm({ lastSyncedAt: null, companies: 0, tierField: null }))))
    expect(out).toContain('The first sync with Twenty is running')
    expect(out).not.toMatch(/fetch/i)
    expect(out).not.toContain('Tiers are optional')
  })

  it('treats a CRM without a tier field as fine: tiers are optional', async () => {
    const html = await render(CrmStatus, props(crm({ tierField: null })))
    const out = text(html)
    expect(out).toContain('Tiers are optional')
    expect(out).toContain('every client counts the same')
    expect(out).not.toContain('tier field tier')
    expect(html).toContain('href="/settings-connector-apps"')
  })

  it('shows a failed sync and that Kept retries by itself', async () => {
    expect(text(await render(CrmStatus, props(crm({ lastError: 'HttpRequestException' }))))).toContain('The last sync failed (HttpRequestException). Kept tries again on its own.')
  })

  it('renders in Hebrew', async () => {
    const out = text(await render(CrmStatus, props(crm({ lastSyncedAt: null })), 'he'))
    expect(out).toContain('הסנכרון הראשון עם Twenty רץ עכשיו')
  })
})

describe('Clients without a CRM', () => {
  it('says the list fills itself once a CRM is connected, links to Connections and keeps tiers optional', async () => {
    const html = await render(NoCrm, {})
    const out = text(html)
    expect(out).toContain('Your clients fill in by themselves')
    expect(out).toContain('Tiers are optional')
    expect(out).not.toMatch(/fetch/i)
    expect(html).toContain('href="/settings-connector-apps"')
  })
})
