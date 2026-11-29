import { afterEach, describe, expect, it, vi } from 'vitest'
import { ApiError } from '../../api/http'
import { tasksApi, type Task } from '../../api/tasks'
import { dayAt } from '../../test/fixtures'
import { mount, textOf, type TestNode } from '../../test/mount'
import AddTask from './AddTask.vue'

const flush = () => new Promise((r) => setTimeout(r, 0))
afterEach(() => {
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

const type = (n: TestNode, value: string) => {
  ;(n as unknown as { value: string }).value = value
  n.on.input!({ target: n })
}
const valueOf = (n: TestNode | undefined) => (n as unknown as { value?: string } | undefined)?.value
const sync = { kind: 'meeting' as const, id: 'e1', title: 'Leadership sync', start: dayAt('14:00'), end: dayAt('14:30') }

async function open(slot: { start: string; minutes: number; today: boolean } | null) {
  vi.useFakeTimers({ toFake: ['Date'], now: Date.parse(dayAt('09:07')) })
  vi.stubGlobal('window', { addEventListener() {}, removeEventListener() {} })
  const added: unknown[] = []
  const m = await mount(AddTask, { timeZone: 'UTC', slot, onAdded: () => added.push(1) })
  type(m.find('input')[0]!, 'Call the bank')
  const submit = async () => {
    m.find('form')[0]!.on.submit!({ preventDefault() {} })
    await flush()
  }
  return { m, added, submit }
}

describe('Add: pin to a time', () => {
  it('from a free slot it is pinned at the slot start for the effort; an overlap offers pin anyway or let Kept place it', async () => {
    const create = vi.spyOn(tasksApi, 'create').mockRejectedValueOnce(new ApiError(409, {}, { overlaps: [sync] }))
    const { m, added, submit } = await open({ start: dayAt('13:15'), minutes: 60, today: true })
    expect(textOf(m.root)).toContain('Pinned at 13:15: Kept keeps it there and plans the rest around it.')
    expect(valueOf(m.find('input').find((i) => i.attrs.type === 'date'))).toBe('2026-11-30')
    expect(valueOf(m.find('input').find((i) => i.attrs.type === 'time'))).toBe('13:15')

    await submit()
    expect(create).toHaveBeenLastCalledWith(expect.objectContaining({ effortSeconds: 3600, pinAt: '2026-11-30T13:15:00.000Z', notBefore: undefined, pinAnyway: undefined }))
    expect(textOf(m.root)).toContain("1 hr doesn't fit before Leadership sync at 14:00.")
    const buttons = () => m.find('button').map(textOf)
    expect(buttons()).toEqual(['Pin anyway (overlaps Leadership sync)', 'Let Kept place it', 'Cancel'])
    expect(added).toEqual([])

    create.mockResolvedValue({} as Task)
    await m.click(m.find('button')[0]!)
    await flush()
    expect(create).toHaveBeenLastCalledWith(expect.objectContaining({ pinAt: '2026-11-30T13:15:00.000Z', pinAnyway: true }))
    expect(added).toEqual([1])
  })

  it('let Kept place it: not pinned, from the slot start on', async () => {
    const create = vi.spyOn(tasksApi, 'create').mockRejectedValueOnce(new ApiError(409, {}, { overlaps: [sync, { ...sync, id: 'e2' }] }))
    const { m, submit } = await open({ start: dayAt('13:15'), minutes: 60, today: true })
    await submit()
    expect(m.find('button').map(textOf)[0]).toBe('Pin anyway (overlaps 2 meetings)')

    create.mockResolvedValue({} as Task)
    await m.click(m.find('button')[1]!)
    await flush()
    expect(create).toHaveBeenLastCalledWith(expect.objectContaining({ pinAt: undefined, notBefore: dayAt('13:15') }))
  })

  it('from the Add button Kept places it, unless you pick a time', async () => {
    const create = vi.spyOn(tasksApi, 'create').mockResolvedValue({} as Task)
    const { m, submit } = await open(null)
    expect(textOf(m.root)).toContain('Pick a time')
    expect(m.find('input').some((i) => i.attrs.type === 'time')).toBe(false)
    await submit()
    expect(create).toHaveBeenLastCalledWith(expect.objectContaining({ pinAt: undefined, notBefore: undefined }))
  })
})
