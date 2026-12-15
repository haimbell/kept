import { describe, expect, it } from 'vitest'
import type { AgentDayRun } from '../api/agents'
import { agentDay } from './agentDay'

// Tuesday 1 December in Jerusalem (+02:00): the day runs 22:00Z on the 30th to 22:00Z on the 1st.
const dayStart = '2026-11-30T22:00:00Z'
const dayEnd = '2026-12-01T22:00:00Z'
const now = '2026-12-01T08:30:00Z'
const run = (r: Partial<AgentDayRun>): AgentDayRun => ({
  id: 'r', repo: 'acme/api', branch: 'b', thread: 'acme/api#1', client: null, state: 'working', startedAt: '2026-12-01T07:00:00Z', lastSeenAt: '2026-12-01T08:27:00Z',
  finishedAt: null, summary: null, pullRequestUrl: null, taskId: 't', taskTitle: 'T', taskPlanned: true, dayFrom: '2026-12-01T07:00:00Z', dayTo: '2026-12-01T08:27:00Z',
  taskOpen: true, doneInSource: null, doneSignalId: null, ...r,
})

describe('agentDay', () => {
  it('draws a working run from when it was first heard that day to now', () => {
    const { bars, lines } = agentDay([run({})], dayStart, dayEnd, now)
    expect(lines).toEqual([])
    expect(bars).toMatchObject([{ start: '2026-12-01T07:00:00.000Z', end: now.replace('Z', '.000Z'), live: true, carried: false }])
  })

  it('shows only the part heard on the day for a run carried from yesterday, and ends a finished one where it finished', () => {
    const r = run({ state: 'finished', startedAt: '2026-11-30T12:00:00Z', dayFrom: '2026-12-01T06:05:00Z', dayTo: '2026-12-01T07:35:00Z', finishedAt: '2026-12-01T07:35:00Z' })
    expect(agentDay([r], dayStart, dayEnd, now).bars).toMatchObject([{ start: '2026-12-01T06:05:00.000Z', end: '2026-12-01T07:35:00.000Z', live: false, carried: true }])
  })

  it('makes a run quiet all day a line: idle since its last report, or finished and waiting for review', () => {
    const idle = run({ id: 'i', state: 'idle', startedAt: '2026-11-30T07:00:00Z', lastSeenAt: '2026-11-30T09:45:00Z', dayFrom: null, dayTo: null })
    const review = run({ id: 'f', state: 'finished', startedAt: '2026-11-30T10:00:00Z', lastSeenAt: '2026-11-30T12:40:00Z', finishedAt: '2026-11-30T12:40:00Z', dayFrom: null, dayTo: null })
    const { bars, lines } = agentDay([review, idle], dayStart, dayEnd, now)
    expect(bars).toEqual([])
    expect(lines.map((l) => [l.run.id, l.kind, l.since])).toEqual([['f', 'review', '2026-11-30T12:40:00Z'], ['i', 'idle', '2026-11-30T09:45:00Z']])
  })

  it('folds what waits on you into one list: merged first, then reviews (a finished bar too), then idle; a task marked done leaves it', () => {
    const quiet = { dayFrom: null, dayTo: null, startedAt: '2026-11-30T07:00:00Z' }
    const merged = run({ id: 'm', state: 'finished', ...quiet, lastSeenAt: '2026-11-30T15:00:00Z', finishedAt: '2026-11-30T15:00:00Z', doneInSource: 'merged', doneSignalId: 's-1' })
    const review = run({ id: 'f', state: 'finished', ...quiet, lastSeenAt: '2026-11-30T12:40:00Z', finishedAt: '2026-11-30T12:40:00Z' })
    const idle = run({ id: 'i', state: 'idle', ...quiet, lastSeenAt: '2026-11-30T09:45:00Z' })
    const reviewedAlready = run({ id: 'd', state: 'finished', ...quiet, lastSeenAt: '2026-11-30T11:00:00Z', finishedAt: '2026-11-30T11:00:00Z', taskOpen: false })
    const finishedToday = run({ id: 't', state: 'finished', lastSeenAt: '2026-12-01T08:10:00Z', finishedAt: '2026-12-01T08:10:00Z', dayTo: '2026-12-01T08:10:00Z' })
    const working = run({ id: 'w' })
    const { bars, lines, fold } = agentDay([idle, working, review, finishedToday, merged, reviewedAlready], dayStart, dayEnd, now)
    expect(bars.map((b) => b.run.id)).toEqual(['w', 't'])
    expect(lines.map((l) => [l.run.id, l.kind, l.today])).toEqual([['m', 'merged', false], ['f', 'review', false], ['t', 'review', true], ['i', 'idle', false]])
    expect(fold).toEqual({ review: 2, merged: 1, closed: 0, idle: 1 })
  })

  it('a finished run whose task is done (Kept closed it for GitHub, #192) leaves the fold and keeps its bar for the day', () => {
    const closedToday = run({ id: 'c', state: 'finished', lastSeenAt: '2026-12-01T08:10:00Z', finishedAt: '2026-12-01T08:10:00Z', dayTo: '2026-12-01T08:10:00Z', taskOpen: false })
    const closedEarlier = run({ id: 'e', state: 'finished', dayFrom: null, dayTo: null, startedAt: '2026-11-30T07:00:00Z', lastSeenAt: '2026-11-30T15:00:00Z', finishedAt: '2026-11-30T15:00:00Z', taskOpen: false })
    const { bars, lines, fold } = agentDay([closedToday, closedEarlier], dayStart, dayEnd, now)
    expect(bars.map((b) => b.run.id)).toEqual(['c'])
    expect(lines).toEqual([])
    expect(fold).toEqual({ review: 0, merged: 0, closed: 0, idle: 0 })
  })

  it("doesn't call a past day's working run live", () => {
    const r = run({ dayFrom: '2026-11-30T07:00:00Z', dayTo: '2026-11-30T09:00:00Z', startedAt: '2026-11-30T07:00:00Z' })
    expect(agentDay([r], '2026-11-29T22:00:00Z', dayStart, now).bars).toMatchObject([{ end: '2026-11-30T09:00:00.000Z', live: false }])
  })
})
