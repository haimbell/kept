import { defineComponent, h } from 'vue'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { memberApi, type AttentionList } from '../../api/member'
import { useAttention } from '../../composables/useAttention'
import { mount, textOf, type TestNode } from '../../test/mount'
import AttentionForms from './AttentionForms.vue'

const flush = () => new Promise((r) => setTimeout(r, 0))
afterEach(() => vi.restoreAllMocks())

const list = (): AttentionList => ({
  unassigned: [],
  routines: [],
  toAccept: [{
    task: { id: 't-1', title: 'Q1 partner report', horizon: 'thisWeek', rank: 50, tags: [], effectiveEffortSeconds: 3600, managerEffortSeconds: null, targetAt: null, deadlineAt: '2026-12-04T15:00:00Z', trigger: null, policy: null },
    from: 'Dana',
    fit: { fits: true, placement: [{ start: '2026-12-02T08:00:00Z', end: '2026-12-02T09:00:00Z' }], missingMinutes: 0, risk: null, moves: [] },
  }],
  missed: [],
  team: [],
  handledToday: [],
})

const forms = () => defineComponent({
  setup() {
    const a = useAttention()
    a.set(list())
    return () => h(AttentionForms, { a, only: 'a:t-1' })
  },
})

const button = (m: Awaited<ReturnType<typeof mount>>, label: string) => m.find('button').find((b) => textOf(b).trim() === label)!
const type = (input: TestNode, value: string) => {
  ;(input as unknown as { value: string }).value = value
  input.on.input?.({ target: input })
}

describe('replying to a task someone gave you (clicks)', () => {
  it("Can't by then needs a reason, and sends it", async () => {
    vi.spyOn(memberApi, 'attention').mockResolvedValue({ ...list(), toAccept: [] })
    const cant = vi.spyOn(memberApi, 'cantByThen').mockResolvedValue(undefined)
    const m = await mount(forms(), {})
    expect(textOf(m.root)).toContain('From Dana')
    expect(textOf(m.root)).toContain('Needed by')

    await m.click(button(m, "Can't by then"))
    expect(textOf(m.root)).toContain('Your manager will see why, and it goes back to Dana.')
    const send = button(m, 'Send')
    expect(send.attrs.disabled).toBe(true)

    type(m.find('input').at(-1)!, 'On leave from Thursday')
    await flush()
    m.find('form')[0]!.on.submit?.({ preventDefault: () => undefined })
    await flush()
    expect(cant).toHaveBeenCalledWith('t-1', 'On leave from Thursday')
  })

  it('Accept takes the time Kept proposed; Pick a time sends your own', async () => {
    vi.spyOn(memberApi, 'attention').mockResolvedValue({ ...list(), toAccept: [] })
    const commit = vi.spyOn(memberApi, 'commit').mockResolvedValue({ id: 'c', dueAt: '2026-12-02T09:00:00Z', estimateSeconds: 3600, state: 'open' })
    const m = await mount(forms(), {})
    await m.click(button(m, 'Accept'))
    await flush()
    expect(commit).toHaveBeenLastCalledWith('t-1', '2026-12-02T09:00:00Z', 3600, false)

    const again = await mount(forms(), {})
    await again.click(button(again, 'Pick a time'))
    expect(textOf(again.root)).toContain('Done by')
    type(again.find('input').find((i) => i.attrs.type === 'datetime-local')!, '2026-12-03T10:00')
    await flush()
    await again.click(button(again, 'Accept'))
    await flush()
    expect(commit.mock.calls.at(-1)?.[3]).toBe(true)
  })
})
