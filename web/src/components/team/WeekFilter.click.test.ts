import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { filterKindOf } from '../../lib/personWeekFilter'
import { mount, textOf } from '../../test/mount'
import WeekFilter from './WeekFilter.vue'

const store = new Map<string, string>()
beforeEach(() => {
  store.clear()
  vi.stubGlobal('localStorage', { getItem: (k: string) => store.get(k) ?? null, setItem: (k: string, v: string) => void store.set(k, v) })
})
afterEach(() => vi.unstubAllGlobals())

describe('WeekFilter (clicks)', () => {
  it('hides a kind on a click and remembers it in this browser', async () => {
    const update = vi.fn()
    const m = await mount(WeekFilter, { modelValue: [], 'onUpdate:modelValue': update })
    const buttons = m.find('button')
    expect(buttons.map(textOf)).toEqual(['Their tasks', 'Work you gave', 'Busy', 'Free', 'Off'])
    expect(buttons.every((b) => b.attrs['aria-pressed'] === true)).toBe(true)

    await m.click(buttons[3]!)
    expect(update).toHaveBeenLastCalledWith(['free'])
    expect(JSON.parse(store.get('kept.personWeek.hidden')!)).toEqual(['free'])
  })

  it('starts from what was remembered, ignoring anything unknown', async () => {
    store.set('kept.personWeek.hidden', JSON.stringify(['busy', 'meetings']))
    const update = vi.fn()
    await mount(WeekFilter, { modelValue: [], 'onUpdate:modelValue': update })
    expect(update).toHaveBeenCalledWith(['busy'])
  })

  it('works when storage is blocked', async () => {
    vi.stubGlobal('localStorage', { getItem: () => { throw new Error('blocked') }, setItem: () => { throw new Error('blocked') } })
    const update = vi.fn()
    const m = await mount(WeekFilter, { modelValue: [], 'onUpdate:modelValue': update })
    await m.click(m.find('button')[0]!)
    expect(update).toHaveBeenLastCalledWith(['task'])
  })

  it('tells work you gave apart from their other tasks', () => {
    expect(filterKindOf({ kind: 'task', fromYou: true })).toBe('fromYou')
    expect(filterKindOf({ kind: 'task', fromYou: false })).toBe('task')
    expect(filterKindOf({ kind: 'off', fromYou: false })).toBe('off')
  })
})
