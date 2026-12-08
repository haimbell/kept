import { describe, expect, it } from 'vitest'
import type { TaskRow } from '../api/tasks'
import { defaultSort, dueBucket, matches, nextSort, presetCounts, presetOf, presets, rowStatus, shownRows, sortRows, sourceKind, type Filters } from './taskTable'

const now = new Date('2026-12-08T10:00:00Z')
const zone = 'Europe/Malta'

function row(over: Partial<TaskRow> & { title: string }): TaskRow {
  return {
    id: over.title, owner: { id: 'me', name: 'Dana Levi' }, status: 'open', timeClass: 'flexible', horizon: 'thisWeek', deadlineAt: null, targetAt: null, waitingUntil: null,
    awaitingReply: false, sources: [], plannedAt: null, agent: null,
    activity: { at: '2026-12-08T08:00:00Z', kind: 'created', by: 'you', name: null }, createdAt: '2026-12-01T08:00:00Z', completedAt: null,
    ...over,
  }
}

const agent = (state: 'working' | 'idle' | 'finished') => ({ state, client: 'Claude Code', repo: 'haimbell/kept', lastSeenAt: '2026-12-08T09:58:00Z', finishedAt: null, pullRequestUrl: null })
const f = (over: Partial<Filters> = {}): Filters => ({ ...presets.open, ...over })

describe('rowStatus', () => {
  it('says what your agent is doing on an open task', () => {
    expect(rowStatus(row({ title: 'a', agent: agent('working') }))).toBe('running')
    expect(rowStatus(row({ title: 'a', agent: agent('finished') }))).toBe('review')
    expect(rowStatus(row({ title: 'a', agent: agent('idle') }))).toBe('open')
    expect(rowStatus(row({ title: 'a', status: 'done', agent: agent('finished') }))).toBe('done')
  })
})

describe('dueBucket', () => {
  it('puts a past deadline on open work as overdue, but not on done work', () => {
    expect(dueBucket(row({ title: 'a', deadlineAt: '2026-12-07T09:00:00Z' }), now, zone)).toBe('overdue')
    expect(dueBucket(row({ title: 'a', deadlineAt: '2026-12-07T09:00:00Z', status: 'done' }), now, zone)).toBe('later')
  })

  it('reads today and the next 7 days in the person’s zone', () => {
    expect(dueBucket(row({ title: 'a', deadlineAt: '2026-12-08T15:00:00Z' }), now, zone)).toBe('today')
    // 23:30 UTC on the 8th is already the 9th in Malta.
    expect(dueBucket(row({ title: 'a', deadlineAt: '2026-12-08T23:30:00Z' }), now, zone)).toBe('week')
    expect(dueBucket(row({ title: 'a', deadlineAt: '2026-12-15T12:00:00Z' }), now, zone)).toBe('week')
    expect(dueBucket(row({ title: 'a', deadlineAt: '2026-12-16T12:00:00Z' }), now, zone)).toBe('later')
    expect(dueBucket(row({ title: 'a' }), now, zone)).toBe('none')
  })
})

describe('matches', () => {
  const rows = [
    row({ title: 'Globex: invoice question', sources: [{ kind: 'email', label: null, url: null }], deadlineAt: '2026-12-08T15:00:00Z' }),
    row({ title: 'Initech follow-up', sources: [{ kind: 'zendesk', label: '#8812', url: null }], deadlineAt: '2026-12-07T09:00:00Z' }),
    row({ title: 'Hooli migration', status: 'waiting' }),
    row({ title: 'Fix export timeout', agent: agent('working'), sources: [{ kind: 'github', label: 'kept#418', url: null }] }),
    row({ title: 'Brightpath reply', status: 'done' }),
    row({ title: 'Old doc', status: 'dropped' }),
  ]
  const titles = (x: Filters) => rows.filter((r) => matches(r, x, now, zone)).map((r) => r.title)

  it('shows everything not done by default', () => {
    expect(titles(f())).toEqual(['Globex: invoice question', 'Initech follow-up', 'Hooli migration', 'Fix export timeout'])
  })

  it('filters by status, due and source', () => {
    expect(titles(f({ status: 'done' }))).toEqual(['Brightpath reply'])
    expect(titles(f({ status: 'agents' }))).toEqual(['Fix export timeout'])
    expect(titles(f({ due: 'overdue' }))).toEqual(['Initech follow-up'])
    expect(titles(f({ due: 'week' }))).toEqual(['Globex: invoice question', 'Initech follow-up'])
    expect(titles(f({ source: 'kept' }))).toEqual(['Hooli migration'])
  })

  it('searches titles and source labels, every word', () => {
    expect(titles(f({ q: '8812' }))).toEqual(['Initech follow-up'])
    expect(titles(f({ q: 'fix  418' }))).toEqual(['Fix export timeout'])
    expect(titles(f({ q: 'INVOICE' }))).toEqual(['Globex: invoice question'])
  })

  it('counts each saved filter', () => {
    expect(presetCounts(rows, now, zone)).toEqual({ open: 4, overdue: 1, waiting: 1, agents: 1 })
  })
})

describe('presetOf', () => {
  it('names the saved filter the filters are, or none once changed', () => {
    expect(presetOf(presets.overdue)).toBe('overdue')
    expect(presetOf(f({ q: 'acme' }))).toBeNull()
  })
})

describe('sorting', () => {
  const rows = [
    row({ title: 'b', deadlineAt: '2026-12-10T09:00:00Z' }),
    row({ title: 'a' }),
    row({ title: 'c', deadlineAt: '2026-12-09T09:00:00Z' }),
  ]

  it('sorts by due date with no date last, both ways', () => {
    expect(shownRows(rows, f(), defaultSort, now, zone).map((r) => r.title)).toEqual(['c', 'b', 'a'])
    expect(shownRows(rows, f(), { key: 'due', dir: -1 }, now, zone).map((r) => r.title)).toEqual(['b', 'c', 'a'])
  })

  it('flips the direction when the same column is clicked again', () => {
    expect(nextSort(defaultSort, 'due')).toEqual({ key: 'due', dir: -1 })
    expect(nextSort(defaultSort, 'title')).toEqual({ key: 'title', dir: 1 })
  })

  it('sorts and searches by owner on a team’s work', () => {
    const team = [row({ title: 'x', owner: { id: 'p-tom', name: 'Tom Bar' } }), row({ title: 'y', owner: { id: 'p-maya', name: 'Maya Cohen' } })]
    expect(sortRows(team, { key: 'owner', dir: 1 }).map((r) => r.title)).toEqual(['y', 'x'])
    expect(team.filter((r) => matches(r, f({ q: 'tom' }), now, zone)).map((r) => r.title)).toEqual(['x'])
  })

  it('files work with no source under Kept', () => {
    expect(sourceKind(row({ title: 'a' }))).toBe('kept')
  })
})
