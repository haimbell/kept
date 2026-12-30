import { defineComponent } from 'vue'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { ApiError } from '../../api/http'
import { memberApi, type ConstantView } from '../../api/member'
import { planApi, type WeekView } from '../../api/plan'
import { usePlanEdits, type PlanEdits } from '../../composables/usePlanEdits'
import { blockItem, constantItem, dayAt, meetingItem } from '../../test/fixtures'
import { mount, textOf } from '../../test/mount'
import TimeEdit from './TimeEdit.vue'
import WeekPlan from './WeekPlan.vue'

const flush = () => new Promise((r) => setTimeout(r, 0))
afterEach(() => vi.restoreAllMocks())

async function edits(): Promise<{ e: PlanEdits; reload: ReturnType<typeof vi.fn> }> {
  let e!: PlanEdits
  const reload = vi.fn(async () => undefined)
  await mount(defineComponent({ setup() { e = usePlanEdits({ reload, timeZone: () => 'UTC', dateOf: () => '2026-11-30', now: () => Date.parse(dayAt('09:00')) }); return () => null } }), {})
  return { e, reload }
}
const monday = dayAt('00:00')
const lunch: ConstantView = { id: 'k1', name: 'Lunch', days: ['monday'], durationMinutes: 45, windowStart: '12:00:00', windowEnd: '14:00:00', managerSees: 'unnamed', skippedOn: null, moved: [] }

describe('changing the plan by hand', () => {
  it('a dropped constant moves that day only, offers every day instead, and undoes', async () => {
    const day = vi.spyOn(memberApi, 'moveConstantDay').mockResolvedValue(lunch)
    const reset = vi.spyOn(memberApi, 'resetConstantDay').mockResolvedValue(lunch)
    const update = vi.spyOn(memberApi, 'updateConstant').mockResolvedValue(lunch)
    vi.spyOn(memberApi, 'constants').mockResolvedValue({ mine: [lunch], team: [] })
    const { e, reload } = await edits()

    await e.drop(constantItem(), 'move', { dayStart: monday, start: dayAt('13:30'), end: dayAt('14:15') })
    expect(day).toHaveBeenCalledWith('k1', '2026-11-30', { start: '13:30:00', durationMinutes: 45 })
    expect(reload).toHaveBeenCalled()
    expect(e.toast.value?.message).toBe('Lunch moved to 13:30 on Mon.')
    expect(e.toast.value?.actions.map((a) => a.label)).toEqual(['Every day instead?', 'Undo'])

    e.toast.value!.actions[0]!.run!()
    await flush()
    expect(reset).toHaveBeenCalledWith('k1', '2026-11-30')
    expect(update).toHaveBeenCalledWith('k1', expect.objectContaining({ windowStart: '13:30:00', windowEnd: '14:15:00', durationMinutes: 45 }))
    expect(e.toast.value?.message).toBe('Lunch is at 13:30 every day now.')

    e.toast.value!.actions[0]!.run!()
    await flush()
    expect(update).toHaveBeenLastCalledWith('k1', expect.objectContaining({ windowStart: '12:00:00', windowEnd: '14:00:00' }))
    expect(e.toast.value?.message).toBe('Put back.')
  })

  const undo = { id: 'ch1', moved: 0, earlierId: null, pushedEarlier: 0 }
  const put = { title: 'Write the report', dropped: false, subjectBack: true, putBack: 0, left: [] }

  it('a dropped task is pinned there, and Undo puts it back with what it pushed', async () => {
    const edit = vi.spyOn(planApi, 'editBlock').mockResolvedValue({ id: 'b1', start: '', end: '', pinned: true, effortSeconds: null, undo })
    const change = vi.spyOn(planApi, 'undoChange').mockResolvedValue(put)
    const { e, reload } = await edits()

    await e.drop(blockItem(), 'move', { dayStart: monday, start: dayAt('14:00'), end: dayAt('15:00') })
    expect(edit).toHaveBeenCalledWith('b1', { start: dayAt('14:00'), end: dayAt('15:00'), pinned: true })
    expect(e.toast.value?.message).toBe('Write the report moved to Mon 14:00 and pinned there.')

    e.toast.value!.actions[0]!.run!()
    await flush()
    expect(change).toHaveBeenCalledWith('ch1', false)
    expect(reload).toHaveBeenCalledTimes(2)
    expect(e.toast.value?.message).toBe('Put back.')

    edit.mockResolvedValue({ id: 'b1', start: '', end: '', pinned: true, effortSeconds: null, undo: { ...undo, moved: 2 } })
    change.mockResolvedValue({ ...put, putBack: 1, left: [{ title: 'Call the bank', recurring: false, why: 'taken' }] })
    await e.drop(blockItem(), 'move', { dayStart: monday, start: dayAt('14:00'), end: dayAt('15:00') })
    expect(e.toast.value?.message).toBe('Write the report moved to Mon 14:00 and pinned there. 2 other blocks moved.')
    e.toast.value!.actions[0]!.run!()
    await flush()
    expect(e.toast.value?.message).toBe("Put back. 1 other block went back. Call the bank couldn't go back: its old time is taken.")
  })

  it('an added task offers Undo only when other work made room for it', async () => {
    vi.spyOn(planApi, 'undoChange').mockResolvedValue({ ...put, title: 'Call the bank', dropped: true, subjectBack: false, putBack: 2 })
    const { e } = await edits()
    e.added('Call the bank', undo)
    expect(e.toast.value).toBeNull()
    e.added('Call the bank', { ...undo, moved: 2 })
    expect(e.toast.value?.message).toBe('Call the bank is in your plan. 2 other blocks moved.')
    e.toast.value!.actions[0]!.run!()
    await flush()
    expect(e.toast.value?.message).toBe('Call the bank is off the plan. 2 other blocks went back.')
  })

  it('a moved task that had pushed work aside can put only that back', async () => {
    const change = vi.spyOn(planApi, 'undoChange').mockResolvedValue({ ...put, subjectBack: false, putBack: 3 })
    const { e } = await edits()
    e.moved('Call the bank', { id: 'ch2', moved: 0, earlierId: 'ch1', pushedEarlier: 3 })
    expect(e.toast.value?.actions.map((a) => a.label)).toEqual(['Put back only what it pushed (3)', 'Undo'])
    e.toast.value!.actions[0]!.run!()
    await flush()
    expect(change).toHaveBeenCalledWith('ch1', true)
    expect(e.toast.value?.message).toBe('3 other blocks went back.')
  })

  it('says so when a change can no longer be undone', async () => {
    vi.spyOn(planApi, 'undoChange').mockRejectedValue(new ApiError(404, {}))
    const { e } = await edits()
    e.moved('Call the bank', undo)
    e.toast.value!.actions[0]!.run!()
    await flush()
    expect(e.toast.value).toMatchObject({ message: "Couldn't undo that. The plan is as you see it.", error: true })
  })

  it('resizing a task says its estimate changed', async () => {
    vi.spyOn(planApi, 'editBlock').mockResolvedValue({ id: 'b1', start: '', end: '', pinned: true, effortSeconds: 5400 })
    const { e } = await edits()
    await e.drop(blockItem(), 'resize', { dayStart: monday, start: dayAt('10:00'), end: dayAt('11:30') })
    expect(e.toast.value?.message).toBe('Write the report now takes 1 hr 30 min; its estimate is updated.')
  })

  it('a task dropped onto a meeting stays, and the toast names what it overlaps', async () => {
    const sync = { kind: 'meeting' as const, id: 'e1', title: 'Leadership sync', start: dayAt('14:00'), end: dayAt('14:30') }
    const edit = vi.spyOn(planApi, 'editBlock').mockResolvedValue({ id: 'b1', start: '', end: '', pinned: true, effortSeconds: null, overlaps: [sync], undo })
    const change = vi.spyOn(planApi, 'undoChange').mockResolvedValue(put)
    const { e } = await edits()

    await e.drop(blockItem(), 'move', { dayStart: monday, start: dayAt('14:00'), end: dayAt('15:00') })
    expect(e.toast.value?.message).toBe('Overlaps Leadership sync')
    expect(e.toast.value?.actions.map((a) => a.label)).toEqual(['Keep anyway', 'Undo'])
    e.toast.value!.actions[0]!.run!()
    expect(e.toast.value).toBeNull()
    expect(edit).toHaveBeenCalledTimes(1)

    edit.mockResolvedValue({ id: 'b1', start: '', end: '', pinned: true, effortSeconds: null, overlaps: [sync, { ...sync, id: 'e2', title: 'Client call' }], undo })
    await e.drop(blockItem(), 'move', { dayStart: monday, start: dayAt('14:00'), end: dayAt('15:00') })
    expect(e.toast.value?.message).toBe('Overlaps 2 meetings')
    e.toast.value!.actions[1]!.run!()
    await flush()
    expect(change).toHaveBeenCalledWith('ch1', false)
  })

  it('meetings stay in the calendar they came from', async () => {
    const { e } = await edits()
    expect(e.check(meetingItem())).toEqual({ blocked: 'meeting' })
    e.blocked(meetingItem(), 'meeting')
    expect(e.toast.value).toEqual({ message: 'Meetings come from your calendar; move them there.', actions: [{ label: 'Open in calendar', href: 'https://calendar.example/e1' }], error: false })
  })

  it('work that started stays; a refused time says why', async () => {
    vi.spyOn(planApi, 'editBlock').mockRejectedValue(new ApiError(400, { start: ['Pick a time from now on.'] }))
    const { e } = await edits()
    expect(e.check(blockItem({ start: dayAt('08:30') }))).toEqual({ blocked: 'started' })
    await e.drop(blockItem(), 'move', { dayStart: monday, start: dayAt('14:00'), end: dayAt('15:00') })
    expect(e.toast.value).toMatchObject({ message: 'Pick a time from now on.', error: true })
  })
})

describe('TimeEdit: the same without a mouse', () => {
  const type = (n: { on: Record<string, (e: unknown) => void> }, value: string) => n.on.input!({ target: { value } })

  it('moves a constant every day from its fields', async () => {
    const saved: unknown[] = []
    const m = await mount(TimeEdit, { item: constantItem(), dayStart: monday, now: dayAt('09:00'), onSave: (...a: unknown[]) => saved.push(a) })
    const [start, length] = m.find('input').filter((i) => i.attrs.type !== 'radio')
    expect([start!.attrs.value, length!.attrs.value]).toEqual(['12:30', 45])
    type(start!, '13:30')
    type(length!, '60')
    m.find('input').find((i) => i.attrs.value === 'everyDay')!.on.change!({})
    m.find('form')[0]!.on.submit!({ preventDefault() {} })
    expect(saved).toEqual([['2026-11-30T13:30:00.000Z', '2026-11-30T14:30:00.000Z', 'everyDay']])
  })

  it('pins a task block where its fields say, and unpins a pinned one', async () => {
    const saved: unknown[] = []
    const unpinned: unknown[] = []
    const m = await mount(TimeEdit, { item: blockItem({ pinned: true }), dayStart: monday, now: dayAt('09:00'), onSave: (...a: unknown[]) => saved.push(a), onUnpin: () => unpinned.push(1) })
    expect(m.find('button').map(textOf)).toEqual(['Pin here', 'Unpin'])
    type(m.find('input')[0]!, '15:00')
    await m.click(m.find('button')[1]!)
    m.find('form')[0]!.on.submit!({ preventDefault() {} })
    expect(unpinned).toEqual([1])
    expect(saved).toEqual([['2026-11-30T15:00:00.000Z', '2026-11-30T16:00:00.000Z', 'day']])
  })
})

describe('Replan week', () => {
  const week: WeekView = { start: '2026-11-30', timeZone: 'UTC', days: [], report: { notFitted: [], atRisk: [], switchCount: 0, moves: [], recurringBelowMinimum: [] } }

  it('says what it did, or why nothing changed', async () => {
    vi.spyOn(planApi, 'week').mockResolvedValue(week)
    vi.spyOn(memberApi, 'commitmentSummary').mockResolvedValue({ kept: 0, due: 0, pastWindowTaskIds: [] })
    const replan = vi.spyOn(planApi, 'replan').mockResolvedValue({ replan: { openTasks: 0, recurring: 0, moved: 0, placed: 0, didNotFit: 0, pinned: 0 } } as never)
    const m = await mount(WeekPlan, {})
    await flush()

    const button = () => m.find('button').find((b) => textOf(b) === 'Replan week')!
    await m.click(button())
    await flush()
    expect(replan).toHaveBeenCalledWith({ date: '2026-11-30' })
    expect(textOf(m.root)).toContain('No tasks to place yet: add one or connect a source. Constants stay where you put them.')

    replan.mockResolvedValue({ replan: { openTasks: 5, recurring: 0, moved: 3, placed: 0, didNotFit: 1, pinned: 0 } } as never)
    await m.click(button())
    await flush()
    expect(textOf(m.root)).toContain("Moved 3 tasks · 1 didn't fit this week")
  })
})
