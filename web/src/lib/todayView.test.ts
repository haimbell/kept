import { describe, expect, it } from 'vitest'
import { modeQuery, todayMode } from './todayView'

describe('todayMode', () => {
  it('is the week only for ?view=week', () => {
    expect(todayMode({ view: 'week' })).toBe('week')
    expect(todayMode({})).toBe('day')
    expect(todayMode({ view: 'month' })).toBe('day')
  })

  it('is All work for ?view=all', () => {
    expect(todayMode({ view: 'all' })).toBe('all')
  })
})

describe('modeQuery', () => {
  it('opens the week from the day shown, as a shareable ?view=week&start=', () => {
    expect(modeQuery({ date: '2026-11-29', task: 't-1' }, 'week')).toEqual({ view: 'week', start: '2026-11-29' })
    expect(modeQuery({}, 'week')).toEqual({ view: 'week' })
  })

  it('goes back to the day at the week’s start, or today', () => {
    expect(modeQuery({ view: 'week', start: '2026-12-06' }, 'day')).toEqual({ date: '2026-12-06' })
    expect(modeQuery({ view: 'week' }, 'day')).toEqual({})
  })

  it('opens All work without a date, and the day from it at today', () => {
    expect(modeQuery({ date: '2026-11-29', task: 't-1' }, 'all')).toEqual({ view: 'all' })
    expect(modeQuery({ view: 'all', task: 't-1' }, 'day')).toEqual({})
  })

  it('keeps the "need you" drawer open across the switch', () => {
    expect(modeQuery({ attention: 'a:t-1' }, 'week')).toEqual({ attention: 'a:t-1', view: 'week' })
    expect(modeQuery({ view: 'week', attention: 'all' }, 'day')).toEqual({ attention: 'all' })
  })
})
