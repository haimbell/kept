import { describe, expect, it } from 'vitest'
import { item } from '../test/fixtures'
import { feedbackActions, itemTitle, outcomeLine, ruleWhere } from './incoming'

const zone = 'Asia/Jerusalem'
const now = new Date('2026-12-03T08:40:00Z') // 10:40 in Jerusalem

describe('outcomeLine', () => {
  it('says when new work is planned today, in the person’s time zone', () => {
    expect(outcomeLine(item(), zone, 'en', now)).toEqual({ key: 'incoming.outcome.plannedAt', values: { when: '11:30' } })
  })

  it('names the day when it is planned on another day', () => {
    const line = outcomeLine(item({ work: { ...item().work!, plannedAt: '2026-12-07T07:00:00Z' } }), zone, 'en', now)
    expect(line.key).toBe('incoming.outcome.plannedAt')
    expect(line.values.when).toMatch(/Mon/)
  })

  it('names the existing task a signal was linked to', () => {
    expect(outcomeLine(item({ outcome: 'linked', work: { ...item().work!, plannedAt: null } }), zone, 'en', now)).toEqual({
      key: 'incoming.outcome.linkedTo',
      values: { title: 'Confirm the seat count with Adèle' },
    })
  })

  it('covers ignored, calendar, pending, work given elsewhere and closed work', () => {
    expect(outcomeLine(item({ outcome: 'ignored', work: null }), zone, 'en', now).key).toBe('incoming.outcome.ignored')
    expect(outcomeLine(item({ outcome: 'calendar', work: null }), zone, 'en', now).key).toBe('incoming.outcome.calendar')
    expect(outcomeLine(item({ outcome: 'pending', work: null }), zone, 'en', now).key).toBe('incoming.outcome.pending')
    expect(outcomeLine(item({ assignedElsewhere: true, work: null }), zone, 'en', now).key).toBe('incoming.outcome.elsewhere')
    expect(outcomeLine(item({ work: { ...item().work!, status: 'done' } }), zone, 'en', now).key).toBe('incoming.outcome.done')
    expect(outcomeLine(item({ work: { ...item().work!, plannedAt: null } }), zone, 'en', now).key).toBe('incoming.outcome.notPlanned')
  })

  it('says work done in its source was done there', () => {
    const done = item({ provider: 'twenty', resolvedInSource: true, work: { ...item().work!, status: 'done' } })
    expect(outcomeLine(done, zone, 'en', now, () => 'Twenty')).toEqual({
      key: 'incoming.outcome.doneInSource',
      values: { title: 'Confirm the seat count with Adèle', source: 'Twenty' },
    })
  })
})

describe('feedbackActions', () => {
  it('offers Not relevant, Not now and Wrong on open work Kept planned or linked', () => {
    expect(feedbackActions(item())).toEqual(['notRelevant', 'notNow', 'wrong'])
    expect(feedbackActions(item({ outcome: 'linked' }))).toEqual(['notRelevant', 'notNow', 'wrong'])
  })

  it('offers only Wrong on something it ignored', () => {
    expect(feedbackActions(item({ outcome: 'ignored', work: null }))).toEqual(['wrong'])
  })

  it('offers nothing for busy time or once the person has corrected it', () => {
    expect(feedbackActions(item({ outcome: 'calendar', work: null }))).toEqual([])
    expect(feedbackActions(item({ feedback: 'notNow' }))).toEqual([])
    expect(feedbackActions(item({ outcome: 'pending', work: null }))).toEqual([])
  })
})

describe('itemTitle', () => {
  it('shows the work’s title, else the source item’s', () => {
    expect(itemTitle(item())).toBe('Confirm the seat count with Adèle')
    expect(itemTitle(item({ work: null }))).toBe('Seat count before the renewal')
  })
})

describe('ruleWhere', () => {
  it('names the channel, else the sender, else nothing', () => {
    expect(ruleWhere({ channel: '#random', actor: 'dana' })).toEqual({ key: 'inChannel', values: { value: '#random' } })
    expect(ruleWhere({ channel: null, actor: 'dana@acme.example' })).toEqual({ key: 'fromSender', values: { value: 'dana@acme.example' } })
    expect(ruleWhere({ channel: null, actor: null })).toBeNull()
  })
})
