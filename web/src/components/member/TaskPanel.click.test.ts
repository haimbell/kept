import { afterEach, describe, expect, it, vi } from 'vitest'
import { memberApi, type TaskPanel as Panel } from '../../api/member'
import type { FeedbackResult } from '../../api/incoming'
import { mount, textOf } from '../../test/mount'
import TaskPanel from './TaskPanel.vue'

const flush = () => new Promise((r) => setTimeout(r, 0))
afterEach(() => vi.restoreAllMocks())

function panel(over: Partial<Panel> = {}): Panel {
  return {
    id: 't1', title: 'Newsletter: product updates', notes: null, status: 'open', timeClass: 'flexible', horizon: 'thisWeek', rank: 50, tags: [],
    sources: [], trigger: null, policy: null, targetAt: null, deadlineAt: null, windowEnd: null, commitment: null, effortSeconds: null,
    managerEffortSeconds: null, hintEffortSeconds: null, effectiveEffortSeconds: 1200, remainingMinutes: 20, minBlockMinutes: 20, splittable: false,
    context: null, planned: [], why: null, history: [], startedAt: null, mine: true, canEdit: true, recapAvailable: false,
    client: null, links: [], people: [], detailsAvailable: false, canDismiss: true, ...over,
  } as Panel
}

const result = (rule: boolean) => ({ effect: 'dropped', rule: rule ? { id: 'r1' } : null, item: {} }) as unknown as FeedbackResult

describe('Not relevant on the task panel (clicks)', () => {
  it('asks just this one or things like this, then drops it and says what it did', async () => {
    const load = vi.spyOn(memberApi, 'panel').mockResolvedValueOnce(panel()).mockResolvedValue(panel({ status: 'dropped', canDismiss: false }))
    const notRelevant = vi.spyOn(memberApi, 'notRelevant').mockResolvedValue(result(true))
    const m = await mount(TaskPanel, { taskId: 't1', timeZone: 'UTC', now: null })
    await flush()
    const button = (label: string) => m.find('button').find((b) => textOf(b).trim() === label)
    expect(textOf(m.root)).not.toContain('Drop it from your plan?')
    await m.click(button('Not relevant')!)
    expect(textOf(m.root)).toContain('Drop it from your plan?')
    await m.click(button('And things like this')!)
    await flush()
    expect(notRelevant).toHaveBeenCalledWith('t1', true)
    expect(load).toHaveBeenCalledTimes(2)
    expect(textOf(m.root)).toContain('Dropped. Kept will skip things like this from now on.')
    expect(button('Not relevant')).toBeUndefined()
  })

  it('is not offered on work that did not come from your tools', async () => {
    vi.spyOn(memberApi, 'panel').mockResolvedValue(panel({ canDismiss: false }))
    const m = await mount(TaskPanel, { taskId: 't1', timeZone: 'UTC', now: null })
    await flush()
    expect(m.find('button').some((b) => textOf(b).trim() === 'Not relevant')).toBe(false)
  })
})

describe('Coding agents on the task panel', () => {
  it('shows each run: working with when it was last heard from, finished for review with what it did and its PR', async () => {
    vi.useFakeTimers({ toFake: ['Date'] })
    vi.setSystemTime(new Date('2026-12-07T10:30:00Z'))
    vi.spyOn(memberApi, 'panel').mockResolvedValue(panel({
      agents: [
        { id: 'a1', repo: 'acme/api', branch: 'fix-links', thread: 'acme/api#45', client: 'Claude Code', state: 'working',
          startedAt: '2026-12-07T10:00:00Z', lastSeenAt: '2026-12-07T10:27:00Z', finishedAt: null, summary: null, pullRequestUrl: null },
        { id: 'a2', repo: 'acme/web', branch: 'fix-links', thread: null, client: null, state: 'idle',
          startedAt: '2026-12-07T09:00:00Z', lastSeenAt: '2026-12-07T09:40:00Z', finishedAt: null, summary: null, pullRequestUrl: null },
        { id: 'a3', repo: 'acme/web', branch: 'brand-picker', thread: 'acme/web#9', client: null, state: 'finished',
          startedAt: '2026-12-07T08:00:00Z', lastSeenAt: '2026-12-07T09:02:00Z', finishedAt: '2026-12-07T09:02:00Z',
          summary: 'Picker lists the brands.', pullRequestUrl: 'https://github.com/acme/web/pull/10' },
      ],
    }))
    const m = await mount(TaskPanel, { taskId: 't1', timeZone: 'UTC', now: null })
    await flush()
    vi.useRealTimers()
    const text = textOf(m.root)
    expect(text).toContain('Agent working')
    expect(text).toContain('api#45 · heard 3 min ago')
    expect(text).toContain('Agent idle')
    expect(text).toContain('web · fix-links · since 09:40')
    expect(text).toContain('Agent finished · review')
    expect(text).toContain('web#9 · 09:02')
    expect(text).toContain('Picker lists the brands.')
    expect(m.find('a').some((a) => a.attrs.href === 'https://github.com/acme/web/pull/10')).toBe(true)
  })

  it('shows nothing when no agent worked on it', async () => {
    vi.spyOn(memberApi, 'panel').mockResolvedValue(panel())
    const m = await mount(TaskPanel, { taskId: 't1', timeZone: 'UTC', now: null })
    await flush()
    expect(textOf(m.root)).not.toContain('Agent')
  })
})
