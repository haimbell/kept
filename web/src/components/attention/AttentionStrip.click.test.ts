import { defineComponent, h } from 'vue'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { CurrentUser } from '../../api/auth'
import { memberApi, type AttentionList } from '../../api/member'
import { useAttention, type Attention } from '../../composables/useAttention'
import { currentUser } from '../../session'
import { mount, textOf } from '../../test/mount'
import AttentionStrip from './AttentionStrip.vue'

const flush = () => new Promise((r) => setTimeout(r, 0))
const user: CurrentUser = {
  id: 'u', displayName: 'Maya', email: 'maya@halden.example', language: 'en', timeZone: 'Asia/Jerusalem', roles: ['member'],
  org: { id: 'o', name: 'Halden', mode: 'organisation' }, jobRole: null, teams: [], setup: { step: null, template: null, completedAt: '2026-11-01T00:00:00Z' }, mustChangePassword: false,
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(new Date('2026-12-01T12:00:00Z')) // Tuesday 14:00 in Jerusalem
  currentUser.value = user
  // The strip's TransitionGroup looks for DOM elements when it re-renders; the test renderer has none.
  vi.stubGlobal('Element', class {})
})
afterEach(async () => {
  // Unmount while the stub is still there: a re-render left pending would otherwise run without Element (CI only).
  await flush()
  for (const m of mounted.splice(0)) m.unmount()
  vi.useRealTimers()
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
  currentUser.value = null
})

// Missed Monday 13:40; the plan has already put it at 14:15 today, until 15:15.
const list = (deadlineAt: string | null): AttentionList => ({
  unassigned: [], toAccept: [], routines: [], team: [], handledToday: [],
  missed: [{
    commitmentId: 'c-1', dueAt: '2026-11-30T11:40:00Z', fit: null, placed: [{ start: '2026-12-01T12:15:00Z', end: '2026-12-01T13:15:00Z' }],
    task: { id: 't-2', title: 'Initech follow-up', horizon: 'today', rank: 2, tags: [], effectiveEffortSeconds: 3600, managerEffortSeconds: null, targetAt: null, deadlineAt, trigger: null, policy: null },
  }],
})

const mounted: Array<{ unmount: () => void }> = []
const open = async (c: Parameters<typeof mount>[0]) => {
  const m = await mount(c, {})
  mounted.push(m)
  return m
}

let state: Attention
const strip = (l: AttentionList) => defineComponent({
  setup() {
    state = useAttention()
    state.set(l)
    return () => h(AttentionStrip, { a: state })
  },
})
const button = (m: Awaited<ReturnType<typeof mount>>, label: string) => m.find('button').find((b) => textOf(b).trim() === label)!

describe('a missed commitment Kept has already moved (clicks)', () => {
  it('says where Kept moved it and offers Confirm and Pick another time', async () => {
    const m = await open(strip(list(null)))
    expect(textOf(m.root)).toContain('Missed Mon 13:40 · Initech follow-up · Kept moved it to 14:15')
    expect(button(m, 'Confirm 14:15')).toBeTruthy()
    expect(button(m, 'Pick another time')).toBeTruthy()
  })

  it('Confirm records the new commitment at the end of the placed block, and the miss is gone', async () => {
    const reschedule = vi.spyOn(memberApi, 'reschedule').mockResolvedValue({ id: 'c-2', dueAt: '2026-12-01T13:15:00Z', estimateSeconds: 3600, state: 'open' } as never)
    vi.spyOn(memberApi, 'attention').mockResolvedValue({ ...list('2026-12-03T15:00:00Z'), missed: [] })
    // Its deadline is Thursday: 15:15 today is still inside the window, so no reason is needed.
    const m = await open(strip(list('2026-12-03T15:00:00Z')))
    await m.click(button(m, 'Confirm 14:15'))
    await flush()
    expect(reschedule).toHaveBeenCalledWith('c-1', '2026-12-01T13:15:00Z', undefined)
    expect(m.router.currentRoute.value.query.attention).toBeUndefined()
    expect(textOf(m.root)).not.toContain('Initech follow-up')
  })

  it('past the window, Confirm opens the form at Kept\'s time to say what happened first', async () => {
    const reschedule = vi.spyOn(memberApi, 'reschedule')
    const m = await open(strip(list(null)))
    await m.click(button(m, 'Confirm 14:15'))
    await flush()
    expect(reschedule).not.toHaveBeenCalled()
    expect(m.router.currentRoute.value.query.attention).toBe('m:c-1')
    expect(state.missed['c-1']!.when).toBe('2026-12-01T13:15:00Z')
  })

  it('Pick another time opens the form on its own date and time', async () => {
    const m = await open(strip(list(null)))
    await m.click(button(m, 'Pick another time'))
    await flush()
    expect(m.router.currentRoute.value.query.attention).toBe('m:c-1')
    expect(state.missed['c-1']!.when).toBe('custom')
  })
})
