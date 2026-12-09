import { afterAll, beforeAll, describe, expect, it, vi } from 'vitest'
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

// The sample day is Monday 30 November, seen at 08:00 that morning: its deadlines are still ahead.
beforeAll(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(new Date(at('08:00')))
})
afterAll(() => vi.useRealTimers())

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

  it('says overdue, dated and red, once the deadline has passed; late, amber, when the plan finishes past the target', async () => {
    vi.setSystemTime(new Date(at('15:00')))
    try {
      const atRisk = [{ taskId: 't-Bo', title: 'Reply to Bo', kind: 'pastTarget' as const, plannedEnd: at('16:15'), targetAt: at('15:30'), deadlineAt: '2026-12-01T10:00:00Z' }]
      const html = await render(DayCalendar, { ...props([block('Lina', '15:10', '15:25'), block('Bo', '16:00', '16:15', { targetAt: at('15:30'), deadlineAt: '2026-12-01T10:00:00Z' })]), atRisk })
      expect(html).toContain('<span class="chip due overdue">overdue · Mon, Nov 30</span>')
      expect(html).toContain('<span class="chip due late">late · due Tue 10:00</span>')
    } finally {
      vi.setSystemTime(new Date(at('08:00')))
    }
  })

  it('names the day on the due chip when the deadline is on another day', async () => {
    const html = await render(DayCalendar, props([block('Adèle', '14:40', '15:10', { deadlineAt: '2026-12-01T10:00:00Z' })]))
    expect(html).toContain('<span class="chip due">due Tue 10:00</span>')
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

  it('lets a short free slot give way to the block drawn taller than its time, keeping its box but not its label', async () => {
    // 10:00–10:15 at 64px an hour is 14px, drawn 20px; the free 10:15–10:35 keeps only what's left under it.
    const free = (start: string, end: string): CalendarItem => ({ key: `f:${start}`, variant: 'free', start: at(start), end: at(end), source: { type: 'free', span: { start: at(start), end: at(end) } } })
    const html = await render(DayCalendar, props([block('Lina', '10:00', '10:15'), free('10:15', '10:35'), free('11:00', '12:00')]))
    const [, short, long] = blocks(html)
    expect(short).toMatch(/class="blk free oneline bare"/)
    expect(short).toContain('inset-block-start:151px;')
    expect(long).toMatch(/class="blk free oneline"/)
  })

  it('leaves out a free slot with no room left under the block before it', async () => {
    const free: CalendarItem = { key: 'f', variant: 'free', start: at('10:15'), end: at('10:20'), source: { type: 'free', span: { start: at('10:15'), end: at('10:20') } } }
    const html = await render(DayCalendar, props([block('Lina', '10:00', '10:15'), free]))
    expect(blocks(html)).toHaveLength(1)
  })

  it('stays a button that opens the block', async () => {
    const html = await render(DayCalendar, props([block('Lina', '10:00', '10:15')]))
    expect(blocks(html)[0]).toMatch(/<button type="button" role="listitem" class="blk[^"]*" aria-pressed="false"/)
    expect(text(html)).toContain('Reply to Lina')
  })
})

describe('DayCalendar: everything on the day can be clicked', () => {
  const constant: CalendarItem = {
    key: 'c:k1:lunch', variant: 'constant', start: at('12:30'), end: at('13:15'),
    source: { type: 'constant', constant: { id: 'k1', name: 'Lunch', start: at('12:30'), end: at('13:15'), minutes: 45, fullRoom: true, setByManager: false } },
  }
  const free: CalendarItem = { key: 'f:13:45', variant: 'free', start: at('13:45'), end: at('15:00'), source: { type: 'free', span: { start: at('13:45'), end: at('15:00') } } }

  it('draws constants and free slots as buttons, with their name as the accessible text', async () => {
    const html = await render(DayCalendar, props([constant, free]))
    const [c, f] = blocks(html)
    expect(c).toMatch(/<button type="button" role="listitem" class="blk constant[^"]*" aria-pressed="false"/)
    expect(f).toMatch(/<button type="button" role="listitem" class="blk free[^"]*" aria-pressed="false"/)
    expect(text(html)).toContain('Constant · Lunch')
    expect(text(html)).toContain('Free · 1 hr 15 min')
  })

  it('stays plain, unclickable boxes when not selectable', async () => {
    const html = await render(DayCalendar, { ...props([constant, free]), selectable: false })
    expect(blocks(html)).toHaveLength(0)
    expect(html).toContain('<div role="listitem" class="blk constant')
  })
})

describe('DayCalendar overlaps', () => {
  it('marks a pinned block that sits on a meeting, and says what in the tooltip and for screen readers', async () => {
    const item = block('Lina', '10:00', '11:30')
    if (item.source.type === 'block') {
      item.source.block.pinned = true
      item.source.block.overlaps = [{ kind: 'meeting', id: 'e1', title: 'Leadership sync', start: at('10:30'), end: at('11:00') }]
    }
    const html = await render(DayCalendar, props([item, block('Noa', '12:00', '13:00')]))
    const [marked, plain] = blocks(html)
    expect(marked).toContain('overlapping')
    expect(marked).toContain('title="10:00–11:30 · Overlaps Leadership sync"')
    expect(html).toContain('<span class="sr-only">, Overlaps Leadership sync</span>')
    expect(html.match(/class="ov"/g)).toHaveLength(1)
    expect(plain).not.toContain('overlapping')
  })

  it('draws a task waiting for your reply dashed, "waiting for you", with the legend saying its time is only held', async () => {
    const html = await render(DayCalendar, { ...props([block('Lina', '10:00', '10:15', { waiting: true }), block('Q1', '11:00', '12:00', { waiting: true }), block('Firm', '13:00', '14:00')]), legend: true })
    const [lina, q1, firm] = blocks(html)
    expect(lina).toMatch(/class="blk deadline oneline tight tentative"/)
    expect(q1).toContain('tentative')
    expect(firm).not.toContain('tentative')
    // One line keeps "waiting for you" as its chip and tells screen readers the due time.
    expect(html).toContain('<span class="chip waiting">waiting for you</span>')
    expect(html).toMatch(/<span class="sr-only">, due 14:00 · /)
    expect(text(html)).toContain('Waiting for your reply · time held')
    // Without anything waiting the legend doesn't mention it.
    expect(text(await render(DayCalendar, { ...props([block('Firm', '13:00', '14:00')]), legend: true }))).not.toContain('Waiting for your reply')
  })
})
