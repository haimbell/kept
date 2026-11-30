import { describe, expect, it } from 'vitest'
import { createI18n } from 'vue-i18n'
import type { DayView } from '../api/plan'
import { localeFiles, mergeLocaleFiles } from '../i18n'
import { allDayEvent } from '../test/fixtures'
import { daySpeech } from './readAloud'

const { t } = createI18n({ legacy: false, locale: 'en', messages: mergeLocaleFiles(localeFiles) }).global
const translate = (key: string, values: Record<string, unknown>, plural: number) => t(key, values, plural)
const summary = { workingMinutes: 0, availableMinutes: 0, meetingMinutes: 0, taskMinutes: 0, plannedMinutes: 0, shoulderMinutes: 0, switchCount: 0, switchMinutes: 0, prepMinutes: 0, wrapUpMinutes: 0, actualMinutes: 0, freeMinutes: 0, constantMinutes: 0 }
const day = (events: DayView['events']): DayView => ({
  date: '2026-11-30', timeZone: 'UTC', dayStart: '2026-11-30T00:00:00Z', dayEnd: '2026-12-01T00:00:00Z', workingHours: [], events, blocks: [], shoulders: [], constants: [], free: [], summary, now: null, report: null,
})

describe('daySpeech', () => {
  it('says which all-day events block the day and which are just there', () => {
    const speech = daySpeech(day([allDayEvent({ title: 'Birthday: Dana', kind: 'note' }), allDayEvent({ id: 'a2', title: 'Out of office' })]), translate, 'en', null)
    expect(speech).toBe("Nothing is planned for the rest of today. You're off all day: Out of office. All day: Birthday: Dana.")
  })
})
