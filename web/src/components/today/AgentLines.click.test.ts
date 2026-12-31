import { afterEach, describe, expect, it, vi } from 'vitest'
import type { AgentDayRun } from '../../api/agents'
import { incomingApi } from '../../api/incoming'
import { agentDay } from '../../lib/agentDay'
import { mount, textOf } from '../../test/mount'
import AgentLines from './AgentLines.vue'

const flush = () => new Promise((r) => setTimeout(r, 0))
afterEach(() => vi.restoreAllMocks())

const quiet = { dayFrom: null, dayTo: null, startedAt: '2026-11-30T07:00:00Z', state: 'finished' as const, finishedAt: '2026-11-30T12:40:00Z', lastSeenAt: '2026-11-30T12:40:00Z' }
const run = (r: Partial<AgentDayRun>): AgentDayRun => ({
  id: 'r', repo: 'acme/api', branch: 'b', thread: 'acme/api#1', client: null, summary: null, pullRequestUrl: null, taskId: 't', taskTitle: 'T', taskPlanned: true,
  taskOpen: true, doneInSource: null, doneSignalId: null, ...quiet, ...r,
})

async function fold() {
  const { lines, fold } = agentDay([
    run({ id: 'a', taskId: 'ta', taskTitle: 'CSV export for affiliate payouts', doneInSource: 'merged', doneSignalId: 'sig-1' }),
    run({ id: 'b', taskId: 'tb', taskTitle: 'Fix SSO redirect for Quillon' }),
  ], '2026-11-30T22:00:00Z', '2026-12-01T22:00:00Z', '2026-12-01T08:30:00Z')
  const changed = vi.fn()
  const open = vi.fn()
  const m = await mount(AgentLines, { lines, fold, timeZone: 'Asia/Jerusalem', onChanged: changed, onOpen: open })
  return { m, changed, open }
}

describe('My agents: what waits on you', () => {
  it('is one folded row until opened, then a line per task with Mark done on the merged one', async () => {
    const { m } = await fold()
    const header = m.find('button', 'fold-h')[0]!
    expect(textOf(header)).toContain('1 to review · 1 merged')
    expect(header.attrs['aria-expanded']).toBeFalsy()
    expect(m.find('li')).toHaveLength(0)

    await m.click(header)
    expect(m.find('button', 'fold-h')[0]!.attrs['aria-expanded']).toBeTruthy()
    const rows = m.find('li').map(textOf)
    expect(rows[0]).toContain('CSV export for affiliate payouts')
    expect(rows[0]).toContain('merged')
    expect(rows[0]).toContain('Mark done')
    expect(rows[1]).toContain('finished Mon · review')
    expect(rows[1]).not.toContain('Mark done')
  })

  it('confirms the suggestion behind Mark done and tells the day to reload', async () => {
    const confirm = vi.spyOn(incomingApi, 'confirmDone').mockResolvedValue(undefined)
    const { m, changed, open } = await fold()
    await m.click(m.find('button', 'fold-h')[0]!)
    await m.click(m.find('button', 'pri')[0]!)
    await flush()
    expect(confirm).toHaveBeenCalledWith('sig-1')
    expect(changed).toHaveBeenCalledOnce()
    // The line itself opens the task.
    await m.click(m.find('button', 'al')[1]!)
    expect(open).toHaveBeenCalledWith('tb')
  })
})
