import { request, query } from './http'
import type { AgentRun } from './member'

/** One of your agents' runs that touches a day, with the task it works on. */
export interface AgentDayRun extends AgentRun {
  taskId: string
  taskTitle: string
  /** Whether the task has room in your plan this week; an agent's run never takes any. */
  taskPlanned: boolean
  /** When it was first and last heard from on this day (start, heartbeats, finish); null when it was quiet all day. */
  dayFrom: string | null
  dayTo: string | null
  /** The task still waits on you; false once you marked it done. */
  taskOpen: boolean
  /** The issue or PR looks done in GitHub ("merged" or "closed"): Kept suggests done, you confirm (#183). */
  doneInSource: 'merged' | 'closed' | null
  /** The Incoming suggestion behind it: Mark done confirms it (incomingApi.confirmDone). */
  doneSignalId: string | null
}

export const agentsApi = {
  /**
   * Your own agents' runs that touch this day (yours only, never a teammate's), one per task (its latest run): started
   * before it ends and still open, or finished on it, or finished earlier on a task you haven't marked done. lib/agentDay
   * splits them into the day's part.
   */
  day: (date?: string) => request<{ runs: AgentDayRun[] }>('GET', `/api/agent-runs${query({ date })}`),
}
