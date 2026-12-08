import { describe, expect, it } from 'vitest'
import { createMemoryHistory, createRouter } from 'vue-router'
import { routes } from './routes'

// The real route table, without the sign-in and setup guards: where old and new links land.
async function land(path: string) {
  const router = createRouter({ history: createMemoryHistory(), routes })
  await router.push(path)
  const r = router.currentRoute.value
  return { name: r.name, query: r.query, path: r.path, meta: r.meta }
}

describe('routes', () => {
  it('sends the old Week page to Today in week mode, keeping its start', async () => {
    expect(await land('/week')).toMatchObject({ name: 'today', query: { view: 'week' } })
    expect(await land('/week?start=2026-11-29')).toMatchObject({ name: 'today', query: { view: 'week', start: '2026-11-29' } })
  })

  it('opens All work on its own page, and sends the old Today mode there with its filter and task', async () => {
    expect(await land('/work')).toMatchObject({ name: 'work' })
    expect(await land('/today?view=all&filter=overdue&task=t-1')).toMatchObject({ name: 'work', query: { filter: 'overdue', task: 't-1' } })
    expect(await land('/today?view=week')).toMatchObject({ name: 'today', query: { view: 'week' } })
  })

  it('sends the old Needs attention page to Today with the "need you" drawer open', async () => {
    expect(await land('/attention')).toMatchObject({ name: 'today', query: { attention: 'all' } })
  })

  it('keeps the settings paths that OAuth callbacks and the wizard link to', async () => {
    expect(await land('/settings/connections?connected=gmail')).toMatchObject({ name: 'settings-connections', query: { connected: 'gmail' }, meta: { group: 'mine' } })
    expect(await land('/settings/connections/consent?provider=gmail')).toMatchObject({ name: 'settings-consent' })
    for (const path of ['/settings/chatbot', '/settings/constants']) expect((await land(path)).meta.group).toBe('mine')
  })

  it('opens My settings on Hours, and puts the organisation’s screens under Admin, for admins', async () => {
    expect(await land('/settings')).toMatchObject({ name: 'settings-hours', path: '/settings/hours' })
    expect(await land('/settings/language')).toMatchObject({ name: 'settings-language', meta: { group: 'mine' } })
    expect(await land('/settings/notifications')).toMatchObject({ name: 'settings-notifications', meta: { group: 'mine' } })
    for (const path of ['/settings/people', '/settings/policies', '/settings/clients', '/settings/connector-apps', '/settings/ai-spend', '/settings/targets']) {
      expect((await land(path)).meta).toMatchObject({ role: 'admin', group: 'admin' })
    }
  })

  it('still knows the old route names, so code that links by name lands on Today', async () => {
    const router = createRouter({ history: createMemoryHistory(), routes })
    await router.push({ name: 'week', query: { start: '2026-12-06' } })
    expect(router.currentRoute.value).toMatchObject({ name: 'today', query: { view: 'week', start: '2026-12-06' } })
  })
})
