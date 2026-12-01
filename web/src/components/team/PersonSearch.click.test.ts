import { afterEach, describe, expect, it, vi } from 'vitest'
import { teamApi, type PersonTask } from '../../api/team'
import { mount, textOf, type TestNode } from '../../test/mount'
import PersonSearch from './PersonSearch.vue'

const flush = () => new Promise((r) => setTimeout(r, 0))
afterEach(() => vi.restoreAllMocks())

const task = (over: Partial<PersonTask>): PersonTask => ({
  taskId: 'x', title: 'X', status: 'open', horizon: 'thisWeek', fromYou: false, nextStart: null, nextEnd: null, deadlineAt: null, completedAt: null, ...over,
})

function type(n: TestNode, value: string) {
  ;(n as unknown as { value: string }).value = value
  n.on.input!({ target: n })
}

describe('PersonSearch (clicks)', () => {
  it('finds their tasks by title, says where each is placed, and opens the priority of open ones', async () => {
    const find = vi.spyOn(teamApi, 'findTasks').mockResolvedValue([
      task({ taskId: 'q1', title: 'Renewal plan · Ostra', fromYou: true, nextStart: '2026-12-03T09:00:00Z', nextEnd: '2026-12-03T10:00:00Z' }),
      task({ taskId: 'crm', title: 'Renewal call · Lumen' }),
      task({ taskId: 'old', title: 'Renewal notes', status: 'done', completedAt: '2026-11-02T12:00:00Z' }),
    ])
    const pick = vi.fn()
    const m = await mount(PersonSearch, { userId: 'brendon', personName: 'Brendon', timeZone: 'UTC', onPick: pick })

    type(m.find('input')[0]!, '  renewal ')
    m.find('form')[0]!.on.submit!({ preventDefault() {} })
    await flush()
    expect(find).toHaveBeenCalledWith('brendon', 'renewal')

    const text = textOf(m.root)
    expect(text).toContain('You gave it')
    expect(text).toContain('Next: Thu, Dec 3 09:00')
    expect(text).toContain('Not placed yet')
    expect(text).toContain('Done')
    expect(text).toContain('Done Mon, Nov 2')

    // Open tasks are buttons; done work isn't.
    const picks = m.find('button', 'psr-pick')
    expect(picks.map(textOf)).toEqual(['Renewal plan · Ostra', 'Renewal call · Lumen'])
    await m.click(picks[1]!)
    expect(pick).toHaveBeenCalledWith({ taskId: 'crm', title: 'Renewal call · Lumen' })
  })

  it('says so when nothing of theirs matches, and never searches an empty box', async () => {
    const find = vi.spyOn(teamApi, 'findTasks').mockResolvedValue([])
    const m = await mount(PersonSearch, { userId: 'brendon', personName: 'Brendon', timeZone: 'UTC' })
    m.find('form')[0]!.on.submit!({ preventDefault() {} })
    await flush()
    expect(find).not.toHaveBeenCalled()

    type(m.find('input')[0]!, 'zephyr')
    m.find('form')[0]!.on.submit!({ preventDefault() {} })
    await flush()
    expect(textOf(m.root)).toContain('No task of theirs matches.')
  })
})
