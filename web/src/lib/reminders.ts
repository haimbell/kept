import type { ReminderLevel } from '../api/reminders'
import { formatMinutes } from './time'

type T = (key: string, values?: Record<string, unknown>) => string

/** A level's name: the admin's, else the shipped level's in the reader's language. */
export function levelName(level: Pick<ReminderLevel, 'key' | 'name'>, t: T): string {
  return level.name ?? (level.key ? t(`reminders.shipped.${level.key}`) : '')
}

/** "Every 1 hr · at the end of a block · also on Slack". */
export function levelSummary(level: Pick<ReminderLevel, 'intervalMinutes' | 'atBlockEnd' | 'bySlack'>, t: T, locale: string): string {
  return [
    t('reminders.every', { interval: formatMinutes(level.intervalMinutes, locale) }),
    level.atBlockEnd ? t('reminders.atBlockEndShort') : null,
    level.bySlack ? t('reminders.bySlackShort') : null,
  ].filter(Boolean).join(' · ')
}

/** The person's own level, one line each: how often, at the end of their blocks or not, by Slack or not. */
export function ownLevelLines(level: Pick<ReminderLevel, 'intervalMinutes' | 'atBlockEnd' | 'bySlack'>, t: T, locale: string): string[] {
  return [
    t('reminders.every', { interval: formatMinutes(level.intervalMinutes, locale) }),
    t(level.atBlockEnd ? 'notifications.ownLevel.atBlockEnd' : 'notifications.ownLevel.notAtBlockEnd'),
    t(level.bySlack ? 'notifications.ownLevel.bySlack' : 'notifications.ownLevel.notBySlack'),
  ]
}

export type IntervalUnit = 'minutes' | 'hours' | 'days'

/** An interval as the form edits it: the largest unit it divides into evenly. */
export function splitInterval(minutes: number): { value: number; unit: IntervalUnit } {
  if (minutes % (24 * 60) === 0) return { value: minutes / (24 * 60), unit: 'days' }
  if (minutes % 60 === 0) return { value: minutes / 60, unit: 'hours' }
  return { value: minutes, unit: 'minutes' }
}

export function toMinutes(value: number, unit: IntervalUnit): number {
  return Math.round(value * (unit === 'days' ? 24 * 60 : unit === 'hours' ? 60 : 1))
}

/** How long something has waited, roughly: "40 min", "3 hr", "2 days". */
export function waitedFor(since: string, now: Date, locale: string): string {
  const minutes = Math.max(0, Math.round((now.getTime() - Date.parse(since)) / 60_000))
  if (minutes < 60) return formatMinutes(minutes, locale)
  if (minutes < 24 * 60) return formatMinutes(Math.floor(minutes / 60) * 60, locale)
  return new Intl.NumberFormat(locale, { style: 'unit', unit: 'day', unitDisplay: 'long' }).format(Math.floor(minutes / (24 * 60)))
}
