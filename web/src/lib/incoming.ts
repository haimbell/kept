import type { IncomingItem, IntakeFeedback, IntakeRule } from '../api/incoming'
import { formatSlot } from './moveSlots'
import { formatTime, todayIn } from './time'

/** A translation key and its values, so the pure logic stays testable without i18n. */
export interface Line {
  key: string
  values: Record<string, string>
}

/**
 * What intake did with an item, as one short line: "Planned at 11:30", "Linked to …", "Ignored", "On your calendar",
 * "Done in Twenty: …" (work done in its source; sourceName names the provider).
 */
export function outcomeLine(item: IncomingItem, timeZone: string, locale: string, now: Date = new Date(), sourceName: (provider: string) => string = (p) => p): Line {
  if (item.assignedElsewhere) return { key: 'incoming.outcome.elsewhere', values: {} }
  const work = item.work
  switch (item.outcome) {
    case 'created':
    case 'linked': {
      if (!work) return { key: `incoming.outcome.${item.outcome}`, values: {} }
      if (work.status === 'done' && item.resolvedInSource) return { key: 'incoming.outcome.doneInSource', values: { title: work.title, source: sourceName(item.provider) } }
      if (work.status === 'done') return { key: 'incoming.outcome.done', values: { title: work.title } }
      if (work.status === 'dropped') return { key: 'incoming.outcome.dropped', values: { title: work.title } }
      const when = work.plannedAt ? plannedWhen(work.plannedAt, timeZone, locale, now) : null
      if (item.outcome === 'linked') {
        return when ? { key: 'incoming.outcome.linkedPlanned', values: { title: work.title, when } } : { key: 'incoming.outcome.linkedTo', values: { title: work.title } }
      }
      return when ? { key: 'incoming.outcome.plannedAt', values: { when } } : { key: 'incoming.outcome.notPlanned', values: {} }
    }
    case 'ignored': return { key: 'incoming.outcome.ignored', values: {} }
    case 'calendar': return { key: 'incoming.outcome.calendar', values: {} }
    default: return { key: 'incoming.outcome.pending', values: {} }
  }
}

/** "11:30" today, else "Tue 8 Dec, 09:30". */
export function plannedWhen(at: string, timeZone: string, locale: string, now: Date = new Date()): string {
  return todayIn(timeZone, new Date(at)) === todayIn(timeZone, now) ? formatTime(at, timeZone, locale) : formatSlot(at, timeZone, locale)
}

export type FeedbackKind = Exclude<IntakeFeedback, 'none'>

/**
 * The one-tap corrections an item offers. Open work Kept planned or linked: Not relevant, Not now, Wrong (on a policy's
 * task, Not relevant is recorded and the policy keeps the owner). Something it ignored: Wrong (plan it after all).
 * Busy time from the calendar and items already corrected: none.
 */
export function feedbackActions(item: IncomingItem): FeedbackKind[] {
  if (item.feedback !== 'none' || item.outcome === 'pending' || item.outcome === 'calendar') return []
  if (item.outcome === 'ignored') return ['wrong']
  if (item.assignedElsewhere) return ['wrong']
  if (item.work && item.work.status !== 'open') return ['wrong']
  return ['notRelevant', 'notNow', 'wrong']
}

/** The feed's title for an item: the work's title when there is work, else the source item's own title. */
export function itemTitle(item: IncomingItem): string {
  return item.work?.title ?? item.title
}

/** Where a rule applies, narrowest first: a channel ("in #random"), else a sender ("from dana@acme.com"), else anywhere. */
export function ruleWhere(rule: Pick<IntakeRule, 'channel' | 'actor'>): Line | null {
  if (rule.channel) return { key: 'inChannel', values: { value: rule.channel } }
  if (rule.actor) return { key: 'fromSender', values: { value: rule.actor } }
  return null
}
