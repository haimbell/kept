import { describe, expect, it } from 'vitest'
import type { Tile } from '../../lib/gallery'
import { render, text } from '../../test/render'
import AppTile from './AppTile.vue'
import SideDrawer from './SideDrawer.vue'

const tile = (over: Partial<Tile> = {}): Tile => ({ key: 'gmail-shared', kind: 'source', group: 'company', provider: 'gmail-shared', state: 'connected', count: 2, countKey: 'inboxes', ...over })

describe('AppTile', () => {
  it('shows the name with its instance count, the brand tint and a coloured chip, and says it opens a dialog', async () => {
    const html = await render(AppTile, { tile: tile(), name: 'Shared inbox', icon: 'inbox' })
    const t = text(html)
    expect(t).toContain('Shared inbox · 2')
    expect(t).toContain('2 inboxes')
    expect(t).toContain('Connected')
    expect(html).toContain('data-count="2"')
    expect(html).toContain('aria-haspopup="dialog"')
    expect(html).toContain('aria-label="Open Shared inbox · 2 inboxes: Connected"')
    expect(html).toContain('--brand:')
    expect(html).toContain('data-provider="gmail-shared"')
    expect(html).toMatch(/class="(?:chip ok|ok chip)"/)
  })

  it('says "1 workspace" for one Slack, and shows the summary when nothing is connected', async () => {
    expect(text(await render(AppTile, { tile: tile({ key: 'slack', provider: 'slack', count: 1, countKey: 'workspaces' }), name: 'Slack', icon: 'chat' }))).toContain('Slack · 1 1 workspace')
    const none = text(await render(AppTile, { tile: tile({ key: 'slack', provider: 'slack', count: 0, countKey: 'workspaces', state: 'needsSetup' }), name: 'Slack', icon: 'chat', summary: 'Mentions and DMs' }))
    expect(none).toContain('Mentions and DMs')
    expect(none).toContain('Needs setup')
    expect(none).not.toContain('workspace')
  })

  it('counts in Hebrew', async () => {
    const t = text(await render(AppTile, { tile: tile(), name: 'תיבה משותפת', icon: 'inbox' }, 'he'))
    expect(t).toContain('2 תיבות')
    expect(t).toContain('מחובר')
  })

  it('shows an error tile with the error chip', async () => {
    const html = await render(AppTile, { tile: tile({ state: 'error' }), name: 'Shared inbox', icon: 'inbox' })
    expect(html).toContain('data-state="error"')
    expect(text(html)).toContain('Error')
  })
})

describe('SideDrawer', () => {
  it('is a labelled modal dialog with a close button, and renders nothing when closed', async () => {
    const html = await render(SideDrawer, { open: true, title: 'Slack', icon: 'chat', provider: 'slack', chip: { cls: 'ok', label: 'Connected' } })
    expect(html).toContain('role="dialog"')
    expect(html).toContain('aria-modal="true"')
    expect(html).toMatch(/aria-labelledby="(drawer-[^"]+)"[\s\S]*id="\1"/)
    expect(html).toContain('aria-label="Close"')
    expect(text(html)).toContain('Slack Connected')
    expect(text(await render(SideDrawer, { open: false, title: 'Slack', icon: 'chat', provider: 'slack' }))).toBe('')
  })
})
