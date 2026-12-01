import { afterEach, describe, expect, it, vi } from 'vitest'
import { ApiError } from '../../api/http'
import { teamApi } from '../../api/team'
import { mount, textOf } from '../../test/mount'
import PriorityEditor from './PriorityEditor.vue'

const flush = () => new Promise((r) => setTimeout(r, 0))
afterEach(() => vi.restoreAllMocks())

const props = { userId: 'brendon', taskId: 'q1', title: 'Q1 forecast', personName: 'Brendon' }

describe('PriorityEditor (clicks)', () => {
  it('loads the priority of work you gave, saves it and says they will be told', async () => {
    vi.spyOn(teamApi, 'priority').mockResolvedValue({ taskId: 'q1', horizon: 'today', rank: 80 })
    const save = vi.spyOn(teamApi, 'setPriority').mockResolvedValue({ taskId: 'q1', horizon: 'today', rank: 80 })
    const m = await mount(PriorityEditor, props)
    await flush()

    expect(m.find('button').some((b) => textOf(b) === 'Save')).toBe(true)
    m.find('form')[0]!.on.submit!({ preventDefault() {} })
    await flush()
    expect(save).toHaveBeenCalledWith('brendon', 'q1', { horizon: 'today', rank: 80 })
    expect(textOf(m.root)).toContain("Saved. Brendon's week is replanned and they'll be told.")
  })

  it('says so when the task is no longer yours to change', async () => {
    vi.spyOn(teamApi, 'priority').mockRejectedValue(new ApiError(404, {}, {}))
    const m = await mount(PriorityEditor, props)
    await flush()
    expect(textOf(m.root)).toContain('This task is done, private, or no longer theirs.')
    expect(m.find('button').some((b) => textOf(b) === 'Save')).toBe(false)
  })
})
