import { describe, expect, it } from 'vitest'
import { levelName, levelSummary, ownLevelLines, splitInterval, toMinutes, waitedFor } from './reminders'

const t = (key: string, values?: Record<string, unknown>) => (values ? `${key}(${Object.values(values).join(',')})` : key)

describe('reminder levels', () => {
  it("names a shipped level in the reader's language until an admin renames it", () => {
    expect(levelName({ key: 'firm', name: null }, t)).toBe('reminders.shipped.firm')
    expect(levelName({ key: 'firm', name: 'Steady' }, t)).toBe('Steady')
    expect(levelName({ key: null, name: 'Sales floor' }, t)).toBe('Sales floor')
  })

  it('sums a level up: how often, and whether at block end and on Slack', () => {
    expect(levelSummary({ intervalMinutes: 60, atBlockEnd: true, bySlack: false }, t, 'en')).toBe('reminders.every(1 hr) · reminders.atBlockEndShort')
    expect(levelSummary({ intervalMinutes: 30, atBlockEnd: false, bySlack: true }, t, 'en')).toBe('reminders.every(30 min) · reminders.bySlackShort')
  })

  it("spells out a person's own level: how often, and yes or no for block end and Slack", () => {
    expect(ownLevelLines({ intervalMinutes: 60, atBlockEnd: true, bySlack: false }, t, 'en'))
      .toEqual(['reminders.every(1 hr)', 'notifications.ownLevel.atBlockEnd', 'notifications.ownLevel.notBySlack'])
    expect(ownLevelLines({ intervalMinutes: 180, atBlockEnd: false, bySlack: true }, t, 'en'))
      .toEqual(['reminders.every(3 hr)', 'notifications.ownLevel.notAtBlockEnd', 'notifications.ownLevel.bySlack'])
  })

  it('edits an interval in the largest unit it divides into, and back', () => {
    expect(splitInterval(45)).toEqual({ value: 45, unit: 'minutes' })
    expect(splitInterval(180)).toEqual({ value: 3, unit: 'hours' })
    expect(splitInterval(2880)).toEqual({ value: 2, unit: 'days' })
    expect(toMinutes(3, 'hours')).toBe(180)
    expect(toMinutes(1.5, 'hours')).toBe(90)
    expect(toMinutes(1, 'days')).toBe(1440)
  })

  it('says roughly how long something waited', () => {
    const now = new Date('2026-12-03T12:00:00Z')
    expect(waitedFor('2026-12-03T11:20:00Z', now, 'en')).toBe('40 min')
    expect(waitedFor('2026-12-03T08:50:00Z', now, 'en')).toBe('3 hr')
    expect(waitedFor('2026-12-01T09:00:00Z', now, 'en')).toBe('2 days')
  })
})
