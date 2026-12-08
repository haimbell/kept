import { describe, expect, it } from 'vitest'
import { gapMinutes, offsetMinutes, periodsOnYourClock, shiftClock, zoneCity } from './zones'

const december = new Date('2026-12-01T08:30:00Z')
const april = new Date('2026-03-29T12:00:00Z') // Malta moved its clocks this morning; Israel did on the 27th.

describe('time zones', () => {
  it('reads a zone offset at an instant', () => {
    expect(offsetMinutes('Europe/Malta', december)).toBe(60)
    expect(offsetMinutes('Asia/Jerusalem', december)).toBe(120)
    expect(offsetMinutes('America/New_York', december)).toBe(-300)
    expect(offsetMinutes('Asia/Kolkata', december)).toBe(330)
    expect(offsetMinutes('UTC', december)).toBe(0)
  })

  it('gives the gap from your clock, per date', () => {
    // Brendon in Malta is an hour behind; Abby in Manila six hours ahead.
    expect(gapMinutes('Europe/Malta', 'Asia/Jerusalem', december)).toBe(-60)
    expect(gapMinutes('Asia/Manila', 'Asia/Jerusalem', december)).toBe(360)
    expect(gapMinutes('Europe/Malta', 'Asia/Jerusalem', april)).toBe(-60)
    expect(gapMinutes('Europe/Malta', 'Asia/Jerusalem', new Date('2026-03-28T12:00:00Z'))).toBe(-120)
  })

  it('moves their working hours onto your clock', () => {
    expect(periodsOnYourClock([{ day: 'monday', start: '09:00:00', end: '17:00:00' }], -60)).toEqual([{ day: 'monday', start: '10:00', end: '18:00' }])
    // Abby works your hours: 15:00–23:00 in Manila is 9:00–17:00 in Israel.
    expect(periodsOnYourClock([{ start: '15:00', end: '23:00' }], 360)).toEqual([{ start: '09:00', end: '17:00' }])
    expect(shiftClock('09:00', 600)).toBe('19:00')
    expect(shiftClock('20:00', 420)).toBe('03:00')
    expect(shiftClock('01:00', -150)).toBe('22:30')
  })

  it('names a zone without a country by its city', () => {
    expect(zoneCity('Asia/Ho_Chi_Minh')).toBe('Ho Chi Minh')
    expect(zoneCity('UTC')).toBe('UTC')
  })
})
