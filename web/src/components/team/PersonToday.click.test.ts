import { afterEach, describe, expect, it, vi } from 'vitest'
import { ApiError } from '../../api/http'
import { teamApi, type PersonToday } from '../../api/team'
import { mount, textOf } from '../../test/mount'
import PersonTodayView from './PersonToday.vue'

const flush = () => new Promise((r) => setTimeout(r, 0))
afterEach(() => {
  vi.restoreAllMocks()
  vi.useRealTimers()
})

// Thursday 3 December 2026, 10:50 in Malta (UTC+1).
const now = new Date('2026-12-03T09:50:00Z')
const today = (over: Partial<PersonToday> = {}): PersonToday => ({
  id: 'maya',
  name: 'Maya',
  timeZone: 'Europe/Malta',
  lastActiveAt: '2026-12-03T09:42:00Z',
  apps: [
    { kind: 'source', provider: 'gmail', name: { en: 'Gmail', he: 'ג׳ימייל' }, icon: 'email', connectedAt: '2026-11-21T08:00:00Z', lastSyncAt: '2026-12-03T09:40:00Z', health: 'ok', sample: false },
    { kind: 'source', provider: 'slack', name: { en: 'Slack', he: 'סלאק' }, icon: 'chat', connectedAt: '2026-11-30T08:00:00Z', lastSyncAt: '2026-12-02T16:05:00Z', health: 'failing', sample: false },
    { kind: 'chatbot', provider: 'mcp', name: { en: 'Claude', he: 'Claude' }, icon: 'chat', connectedAt: '2026-11-25T08:00:00Z', lastSyncAt: null, health: null, sample: false },
  ],
  day: {
    date: '2026-12-03',
    dayStart: '2026-12-02T23:00:00Z',
    dayEnd: '2026-12-03T23:00:00Z',
    workingHours: [{ start: '2026-12-03T08:00:00Z', end: '2026-12-03T16:00:00Z' }],
    items: [
      { kind: 'task', start: '2026-12-03T08:00:00Z', end: '2026-12-03T09:00:00Z', title: 'Renewal plan · Ostra', taskId: 't1', fromYou: true },
      { kind: 'busy', start: '2026-12-03T09:00:00Z', end: '2026-12-03T10:00:00Z', title: null, taskId: null, fromYou: false },
    ],
    constants: [],
    load: { date: '2026-12-03', percent: 40, workMinutes: 120, availableMinutes: 480, off: false },
  },
  ...over,
})

describe('PersonToday (clicks)', () => {
  it('shows when they were last active and each app with how it is syncing', async () => {
    vi.useFakeTimers({ now, toFake: ['Date'] })
    vi.spyOn(teamApi, 'today').mockResolvedValue(today())
    const m = await mount(PersonTodayView, { userId: 'maya', personName: 'Maya' })
    await flush()

    const text = textOf(m.root)
    expect(text).toContain('Last active: today 10:42')
    // Their day is on the Person calendar now (PersonPlan), not repeated here.
    expect(text).not.toContain('Renewal plan · Ostra')
    expect(text).toContain('Gmail')
    expect(text).toContain('last sync today 10:40')
    expect(text).toContain('Syncing')
    expect(text).toContain('last sync yesterday 17:05')
    expect(text).toContain('Sync failing')
    expect(text).toContain('Claude')
    expect(text).toContain('not used yet')
  })

  it('says when they were never active, and retries after a failed load', async () => {
    vi.useFakeTimers({ now, toFake: ['Date'] })
    const get = vi.spyOn(teamApi, 'today').mockRejectedValueOnce(new ApiError(500, {}, {})).mockResolvedValue(today({ lastActiveAt: null, apps: [] }))
    const m = await mount(PersonTodayView, { userId: 'maya', personName: 'Maya' })
    await flush()
    expect(textOf(m.root)).toContain("Couldn't load their day.")

    m.find('button').find((b) => textOf(b) === 'Try again')!.on.click!({})
    await flush()
    expect(get).toHaveBeenCalledTimes(2)
    expect(textOf(m.root)).toContain('Not active in Kept yet')
    expect(textOf(m.root)).toContain("Maya hasn't connected any apps yet.")
  })

  it('steps aside for one line once everything is connected and syncing', async () => {
    vi.useFakeTimers({ now, toFake: ['Date'] })
    const all = today()
    vi.spyOn(teamApi, 'today').mockResolvedValue({ ...all, apps: all.apps.map((a) => (a.kind === 'source' ? { ...a, health: 'ok' as const } : a)) })
    const m = await mount(PersonTodayView, { userId: 'maya', personName: 'Maya' })
    await flush()
    const text = textOf(m.root)
    expect(text).toBe('Last active: today 10:42 · 2 apps syncing')
    expect(m.find('section')).toHaveLength(0)
  })
})
