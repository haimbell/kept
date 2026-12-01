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
