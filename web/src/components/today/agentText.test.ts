import { describe, expect, it } from 'vitest'
import { createI18n } from 'vue-i18n'
import type { AgentDayRun } from '../../api/agents'
import { localeFiles, mergeLocaleFiles } from '../../i18n'
import { agentDay } from '../../lib/agentDay'
import { barRange, carriedFrom, foldLabel, lineState } from './agentText'

const { t } = createI18n({ legacy: false, locale: 'en', fallbackLocale: 'en', messages: mergeLocaleFiles(localeFiles) }).global
const tr = (key: string, values?: Record<string, unknown>) => t(key, values ?? {})
const zone = 'Asia/Jerusalem'
// Tuesday 1 December in Jerusalem (+02:00).
const dayStart = '2026-11-30T22:00:00Z'
const dayEnd = '2026-12-01T22:00:00Z'
const now = '2026-12-01T08:30:00Z'
const run = (r: Partial<AgentDayRun>): AgentDayRun => ({
  id: 'r', repo: 'acme/api', branch: 'b', thread: 'acme/api#1', client: null, state: 'working', startedAt: '2026-12-01T07:00:00Z', lastSeenAt: '2026-12-01T08:27:00Z',
  finishedAt: null, summary: null, pullRequestUrl: null, taskId: 't', taskTitle: 'T', taskPlanned: true, dayFrom: '2026-12-01T07:00:00Z', dayTo: '2026-12-01T08:27:00Z',
  taskOpen: true, doneInSource: null, doneSignalId: null, ...r,
})

describe('agent text', () => {
  it('says a run back at it since an earlier day works since this morning, with "started Mon" as its chip', () => {
    const bar = agentDay([run({ startedAt: '2026-11-30T12:20:00Z', dayFrom: '2026-12-01T03:15:00Z' })], dayStart, dayEnd, now).bars[0]!
    expect(barRange(bar, zone, 'en-GB', tr)).toMatch(/^since 0?5:15$/)
    expect(carriedFrom(bar, zone, 'en-GB', tr)).toBe('started Mon')
  })

  it('keeps the range and the "since" chip for a carried part that ended', () => {
    const bar = agentDay([run({ state: 'finished', startedAt: '2026-11-30T12:20:00Z', dayFrom: '2026-12-01T04:05:00Z', dayTo: '2026-12-01T05:35:00Z', finishedAt: '2026-12-01T05:35:00Z' })],
      dayStart, dayEnd, now).bars[0]!
    expect(barRange(bar, zone, 'en-GB', tr)).toMatch(/^0?6:05–0?7:35$/)
    expect(carriedFrom(bar, zone, 'en-GB', tr)).toBe('since Mon')
  })

  it('names each folded line and sums the fold', () => {
    const quiet = { dayFrom: null, dayTo: null, startedAt: '2026-11-30T07:00:00Z', state: 'finished' as const, finishedAt: '2026-11-30T12:40:00Z', lastSeenAt: '2026-11-30T12:40:00Z' }
    const { lines, fold } = agentDay([
      run({ id: 'm', ...quiet, doneInSource: 'merged', doneSignalId: 's' }),
      run({ id: 'c', ...quiet, doneInSource: 'closed', doneSignalId: 's2' }),
      run({ id: 'f', ...quiet }),
      run({ id: 'today', state: 'finished', finishedAt: '2026-12-01T08:05:00Z', lastSeenAt: '2026-12-01T08:05:00Z', dayTo: '2026-12-01T08:05:00Z' }),
    ], dayStart, dayEnd, now)
    expect(lines.map((l) => lineState(l, zone, 'en-GB', tr))).toEqual(['merged', 'closed in GitHub', 'finished Mon · review', 'finished 10:05 · review'])
    expect(foldLabel(fold, tr)).toBe('2 to review · 1 merged · 1 closed')
  })
})
