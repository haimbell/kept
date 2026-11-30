import { describe, expect, it } from 'vitest'
import { columns, stack } from './calendarLayout'

describe('columns', () => {
  it('leaves blocks that don’t overlap full width', () => {
    expect(columns([{ top: 0, bottom: 20 }, { top: 40, bottom: 60 }])).toEqual([{ col: 0, cols: 1 }, { col: 0, cols: 1 }])
  })

  it('treats blocks that only touch as not overlapping', () => {
    expect(columns([{ top: 0, bottom: 20 }, { top: 20, bottom: 40 }])).toEqual([{ col: 0, cols: 1 }, { col: 0, cols: 1 }])
  })

  it('puts two blocks at the same time side by side', () => {
    expect(columns([{ top: 64, bottom: 84 }, { top: 64, bottom: 84 }])).toEqual([{ col: 0, cols: 2 }, { col: 1, cols: 2 }])
  })

  it('splits short back-to-back blocks drawn taller than their time (15 min at 64px/h, drawn 20px)', () => {
    // 9:45–10:00 and 10:00–10:15: 16px apart, each drawn 20px tall, so on screen they overlap by 4px.
    expect(columns([{ top: 113, bottom: 133 }, { top: 129, bottom: 149 }])).toEqual([{ col: 0, cols: 2 }, { col: 1, cols: 2 }])
  })

  it('gives a chained group one column count and reuses a column once it frees up', () => {
    // A long block, then two short ones beside it one after the other: two columns, the second reused.
    const out = columns([{ top: 0, bottom: 100 }, { top: 10, bottom: 40 }, { top: 50, bottom: 80 }, { top: 200, bottom: 220 }])
    expect(out).toEqual([{ col: 0, cols: 2 }, { col: 1, cols: 2 }, { col: 1, cols: 2 }, { col: 0, cols: 1 }])
  })

  it('uses three columns when three overlap at once, and keeps the given order', () => {
    const out = columns([{ top: 20, bottom: 60 }, { top: 0, bottom: 60 }, { top: 10, bottom: 60 }])
    expect(out).toEqual([{ col: 2, cols: 3 }, { col: 0, cols: 3 }, { col: 1, cols: 3 }])
  })

  it('handles no blocks', () => {
    expect(columns([])).toEqual([])
  })
})

describe('stack (narrow columns)', () => {
  it('stops a short block where the next starts, so the two stack full width (15 min at 48px/h, drawn 20px)', () => {
    // 12:00–12:15 and 12:15–12:45: the first takes 10px of time but is drawn 20px, running 8px into the second.
    const out = stack([{ top: 1, bottom: 21, end: 11 }, { top: 13, bottom: 35, end: 35 }])
    expect(out).toEqual([{ top: 1, bottom: 11 }, { top: 13, bottom: 35 }])
    expect(columns(out)).toEqual([{ col: 0, cols: 1 }, { col: 0, cols: 1 }])
  })

  it('keeps the drawn height when there is room before the next block', () => {
    expect(stack([{ top: 1, bottom: 21, end: 11 }, { top: 40, bottom: 60, end: 60 }])).toEqual([{ top: 1, bottom: 21 }, { top: 40, bottom: 60 }])
  })

  it('leaves blocks that overlap in time as they are, still side by side', () => {
    // A 9:00–10:00 block and a 9:30–9:45 one inside it.
    const out = stack([{ top: 1, bottom: 47, end: 47 }, { top: 25, bottom: 45, end: 35 }])
    expect(out).toEqual([{ top: 1, bottom: 47 }, { top: 25, bottom: 45 }])
    expect(columns(out)).toEqual([{ col: 0, cols: 2 }, { col: 1, cols: 2 }])
  })

  it('stacks a run of short blocks one under the other', () => {
    const out = stack([{ top: 1, bottom: 21, end: 11 }, { top: 13, bottom: 33, end: 23 }, { top: 25, bottom: 45, end: 35 }])
    expect(out).toEqual([{ top: 1, bottom: 11 }, { top: 13, bottom: 23 }, { top: 25, bottom: 45 }])
    expect(columns(out).every((c) => c.cols === 1)).toBe(true)
  })

  it('handles no blocks', () => {
    expect(stack([])).toEqual([])
  })
})
