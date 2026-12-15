import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Block, CalendarEventView, WorkState } from '../../api/plan'
import { teamApi, type PersonPlan } from '../../api/team'
import { mount, textOf, type TestNode } from '../../test/mount'
import PersonPlanView from './PersonPlan.vue'

const flush = () => new Promise((r) => setTimeout(r, 0))
afterEach(() => {
  vi.restoreAllMocks()
  vi.useRealTimers()
})

// Thursday 3 December 2026, 12:00 in Malta (UTC+1): the morning is past.
const now = new Date('2026-12-03T11:00:00Z')
const at = (hhmm: string) => new Date(`2026-12-03T${hhmm}:00+01:00`).toISOString()

const block = (from: string, to: string, title: string, state: WorkState, over: { deadline?: boolean; done?: boolean } = {}): Block => ({
  id: `b-${title}`, start: at(from), end: at(to), blockType: over.deadline ? 'deadline' : 'focus', pinned: false, part: 1, partCount: 1, recurring: null, state,
  task: {
    id: title, title, timeClass: over.deadline ? 'deadlineBound' : 'flexible', horizon: 'thisWeek', rank: 50, tags: [], sources: [], targetAt: null,
    deadlineAt: over.deadline ? at('17:00') : null, context: null, effortSeconds: 3600, goalId: null, done: !!over.done,
  },
})
const event = (from: string, to: string, title: string): CalendarEventView => ({
  id: `e-${from}`, title, start: at(from), end: at(to), allDay: false, kind: 'meeting', fixed: true, audience: 'internal', lateness: 'lateIsOk', url: null, blocksOverride: null,
})

const plan: PersonPlan = {
  week: {
    start: '2026-12-03', timeZone: 'Europe/Malta', report: { notFitted: [], atRisk: [], switchCount: 0, moves: [], recurringBelowMinimum: [] },
    days: [{
      date: '2026-12-03', timeZone: 'Europe/Malta', dayStart: at('00:00'), dayEnd: '2026-12-03T23:00:00Z',
      workingHours: [{ start: at('09:00'), end: at('18:00') }],
      events: [event('09:00', '10:00', 'Pipeline review'), event('11:00', '11:30', 'Personal · busy'), event('11:30', '12:00', '')],
      blocks: [
        block('10:00', '11:00', 'Ship the Ostra contract', 'done', { deadline: true, done: true }),
        block('12:00', '14:00', 'Renewal deck', 'started'),
        block('14:00', '16:00', 'Quarterly numbers', 'notStarted'),
        block('07:00', '09:00', 'Early draft', 'started'),
      ],
      shoulders: [], constants: [], free: [],
      summary: { workingMinutes: 540, availableMinutes: 540, meetingMinutes: 120, taskMinutes: 360, plannedMinutes: 480, shoulderMinutes: 0, switchCount: 0, switchMinutes: 0, prepMinutes: 0, wrapUpMinutes: 0, actualMinutes: 0, freeMinutes: 60, constantMinutes: 0 },
      now: null, report: null,
    }],
  },
  fromYou: [], pastWindow: [], rooms: {},
}

const titled = (n: TestNode, title: string) => n.attrs.title === title

describe('PersonPlan (clicks)', () => {
  it('shows their past work by title and state, meetings by title, private time as Personal · busy, and the state legend', async () => {
    vi.useFakeTimers({ now, toFake: ['Date'] })
    vi.spyOn(teamApi, 'plan').mockResolvedValue(plan)
    const m = await mount(PersonPlanView, { userId: 'maya', personName: 'Maya Cohen', timeZone: 'Europe/Malta', hidden: [], selectedKey: null })
    await flush()

    const text = textOf(m.root)
    expect(text).toContain('DoneStartedNot started')
    const spans = m.find('span', 'pp-b')
    const of = (title: string) => spans.find((s) => titled(s, title))!
    expect(of('Ship the Ostra contract').attrs.class).toContain('st-done')
    expect(textOf(of('Ship the Ostra contract'))).toContain('Done:')
    expect(of('Renewal deck').attrs.class).toContain('st-started')
    expect(of('Quarterly numbers').attrs.class).toContain('st-notStarted')
    expect(spans.filter((s) => ['Pipeline review', 'Personal · busy', 'Busy'].some((t) => titled(s, t)))).toHaveLength(3)
    // A deadline block stays deadline when done; past blocks lose "Flexible · …", future ones keep it.
    expect(m.find('button', 'blk').some((b) => (b.attrs.class as string[]).includes('deadline') && (b.attrs.class as string[]).includes('done'))).toBe(true)
    expect(textOf(of('Renewal deck'))).toContain('Flexible · 2 hr')
    expect(textOf(of('Early draft'))).not.toContain('Flexible')
  })
})
