import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { concerns, deliver, follow, GATHER_MS, liveHeld, liveMotion, MOTION_MS, type LiveTopic } from './live'

const f = (topics: LiveTopic[], person: string | null = null) => ({ topics: new Set(topics), person: person === null ? null : () => person })

describe('which changes a page follows', () => {
  it('a topic it follows, about anyone or about its person', () => {
    expect(concerns(f(['plan']), { topics: ['plan'], users: ['b'] })).toBe(true)
    expect(concerns(f(['plan'], 'dana'), { topics: ['plan'], users: ['dana', 'b'] })).toBe(true)
    expect(concerns(f(['plan'], 'dana'), { topics: ['plan', 'team'], users: null })).toBe(true)
  })

  it('not another person\'s change, nor a topic it doesn\'t follow', () => {
    expect(concerns(f(['plan'], 'dana'), { topics: ['plan'], users: ['brendon'] })).toBe(false)
    expect(concerns(f(['plan', 'incoming']), { topics: ['sources'], users: null })).toBe(false)
  })
})

describe('what the person is in the middle of holds a reload', () => {
  const doc = (selector: string | null, active: Partial<HTMLInputElement> | null = null) =>
    ({ querySelector: (s: string) => (selector && s.includes(selector) ? {} : null), activeElement: active }) as unknown as Document

  it('a drag, an open dialog, or typing in a field', () => {
    expect(liveHeld(doc('.blk.dragging'))).toBe(true)
    expect(liveHeld(doc('[aria-modal="true"]'))).toBe(true)
    expect(liveHeld(doc(null, { tagName: 'INPUT', type: 'text', readOnly: false }))).toBe(true)
    expect(liveHeld(doc(null, { tagName: 'TEXTAREA', readOnly: false }))).toBe(true)
  })

  it('not a ticked checkbox or a focused button', () => {
    expect(liveHeld(doc(null, { tagName: 'INPUT', type: 'checkbox', readOnly: false }))).toBe(false)
    expect(liveHeld(doc(null, { tagName: 'BUTTON' }))).toBe(false)
    expect(liveHeld(doc(null))).toBe(false)
  })
})

describe('reloading', () => {
  beforeEach(() => vi.useFakeTimers())
  afterEach(() => vi.useRealTimers())

  it('changes close together are one reload, with the motion on while it lands', async () => {
    const reload = vi.fn()
    const unfollow = follow(['plan', 'agents'], reload, { person: () => 'dana' })
    deliver({ topics: ['plan'], users: ['dana'] })
    deliver({ topics: ['agents'], users: ['dana'] })
    deliver({ topics: ['plan'], users: ['brendon'] })
    expect(reload).not.toHaveBeenCalled()
    await vi.advanceTimersByTimeAsync(GATHER_MS)
    expect(reload).toHaveBeenCalledOnce()
    expect(liveMotion.value).toBe(true)
    await vi.advanceTimersByTimeAsync(MOTION_MS)
    expect(liveMotion.value).toBe(false)
    unfollow()
  })

  it('a page that left hears nothing', async () => {
    const reload = vi.fn()
    follow(['plan'], reload)()
    deliver({ topics: ['plan'], users: null })
    await vi.advanceTimersByTimeAsync(GATHER_MS * 2)
    expect(reload).not.toHaveBeenCalled()
  })
})
