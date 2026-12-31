import { describe, expect, it } from 'vitest'
import { firefliesFeed } from '../mock/connectionFeed'
import { counts, daysFrom, groupRows, inFilter, rowsOf } from './connectionFeed'

describe('connection feed', () => {
  const rows = rowsOf(firefliesFeed)

  it('counts every item and every skipped one, with late cutting across planned and waiting', () => {
    const c = counts(rows)
    expect(c.all).toBe(12)
    expect(c.skipped).toBe(3)
    expect(c.waiting).toBe(3)
    expect(c.late).toBe(2)
    expect(rows.filter((r) => inFilter(r, 'late')).every((r) => r.type === 'item' && r.item.landing === 'waiting')).toBe(true)
  })

  it('groups Fireflies by meeting, newest first, skipped items after the ones that went to someone', () => {
    const groups = groupRows(rows, 'fireflies', 'Asia/Jerusalem')
    expect(groups.map((g) => g.title)).toEqual(['Acme + Quillon Weekly Catch-up', 'Pricing review: enterprise tier', 'Commercial stand-up'])
    expect(groups[0]!.rows.map((r) => r.type)).toEqual(['item', 'item', 'item', 'item', 'skipped', 'skipped'])
  })

  it('groups other sources by day', () => {
    const groups = groupRows(rows, 'twenty', 'Asia/Jerusalem')
    expect(groups.map((g) => [g.title, g.date])).toEqual([[null, '2026-12-01'], [null, '2026-11-30'], [null, '2026-11-27']])
  })

  it('counts days ahead in the viewer’s zone', () => {
    const now = new Date('2026-12-01T08:30:00Z')
    expect(daysFrom('2026-12-01T21:30:00Z', 'Asia/Jerusalem', now)).toBe(0)
    expect(daysFrom('2026-12-01T22:30:00Z', 'Asia/Jerusalem', now)).toBe(1)
    expect(daysFrom('2026-12-08T12:00:00Z', 'Asia/Jerusalem', now)).toBe(7)
  })
})
