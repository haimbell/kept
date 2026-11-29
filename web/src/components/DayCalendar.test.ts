import { describe, expect, it } from 'vitest'
import type { Block } from '../api/plan'
import type { CalendarItem } from '../lib/planCalendar'
import { render, text } from '../test/render'
import DayCalendar from './DayCalendar.vue'

const dayStart = '2026-11-30T00:00:00Z'
const at = (hm: string) => `2026-11-30T${hm}:00Z`

function block(id: string, start: string, end: string, over: Partial<Block['task'] & object> = {}): CalendarItem {
  const b: Block = {
    id, start: at(start), end: at(end), blockType: 'deadline', pinned: false, part: 1, partCount: 1, recurring: null,
    task: {
      id: `t-${id}`, title: `Reply to ${id}`, timeClass: 'deadline', horizon: 'today', rank: 70, tags: ['key account', '#onboarding'],
      sources: [{ kind: 'email', label: null, url: null }, { kind: 'person', label: 'Maya Cohen', url: null }],
      targetAt: null, deadlineAt: at('14:00'), context: null, effortSeconds: 900, goalId: null, ...over,
    } as Block['task'],
  }
  return { key: `b:${id}`, variant: 'deadline', start: b.start, end: b.end, source: { type: 'block', block: b } }
}

const props = (items: CalendarItem[]) => ({ dayStart, timeZone: 'UTC', items, range: [8, 18], selectable: true })
const blocks = (html: string) => html.match(/<button[^>]*class="blk[^"]*"[^>]*>/g) ?? []

describe('DayCalendar short blocks', () => {
  it('draws a 15-minute block one line, at least 20px tall: title and its due time, the rest for screen readers and the tooltip', async () => {
    const html = await render(DayCalendar, props([block('Lina', '10:00', '10:15')]))
    const [b] = blocks(html)
    expect(b).toMatch(/class="blk deadline oneline tight"/)
    expect(b).toContain('block-size:20px')
    expect(b).toContain('title="10:00–10:15 · key account · #onboarding · Email · From Maya Cohen"')
    expect(html).not.toContain('class="tg"')
    expect(html).not.toContain('class="sr"')
    expect(html).toContain('<span class="chip due">due 14:00</span>')
    expect(html).toMatch(/<span class="sr-only">, key account · #onboarding · Email · From Maya Cohen<\/span>/)
  })

  it('keeps a long block’s tags and sources visible', async () => {
    const html = await render(DayCalendar, props([block('Lina', '10:00', '11:30')]))
    expect(blocks(html)[0]).not.toContain('oneline')
    expect(html).toContain('class="tg"')
    expect(html).not.toContain('sr-only')
  })

  it('puts short back-to-back blocks side by side, and leaves a block apart full width', async () => {
    const html = await render(DayCalendar, props([block('Lina', '09:45', '10:00'), block('Pieter', '10:00', '10:15'), block('Q1', '11:00', '12:00')]))
    const [lina, pieter, q1] = blocks(html)
    expect(lina).toMatch(/class="blk deadline oneline tight col"/)
    expect(lina).toContain('--c:0;--n:2;')
    expect(pieter).toContain('--c:1;--n:2;')
    expect(q1).not.toContain('--n')
    expect(q1).not.toMatch(/\bcol\b/)
  })

  it('stays a button that opens the block', async () => {
    const html = await render(DayCalendar, props([block('Lina', '10:00', '10:15')]))
    expect(blocks(html)[0]).toMatch(/<button type="button" role="listitem" class="blk[^"]*" aria-pressed="false"/)
    expect(text(html)).toContain('Reply to Lina')
  })
})
