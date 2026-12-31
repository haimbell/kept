import type { DoesntFit } from './member'
import { query, request } from './http'
import type { Source, UndoOffer } from './plan'

export type TaskStatus = 'open' | 'done' | 'dropped' | 'waiting'
export type Horizon = 'today' | 'thisWeek' | 'whenThereIsRoom'
export type TimeClass = 'flexible' | 'deadlineBound'

export interface Task {
  id: string
  title: string
  notes: string | null
  timeClass: TimeClass
  horizon: Horizon
  rank: number
  rankPinned: boolean
  effortSeconds: number | null
  managerEffortSeconds: number | null
  hintEffortSeconds: number | null
  effectiveEffortSeconds: number
  minBlockMinutes: number
  splittable: boolean
  contextId: string | null
  targetAt: string | null
  deadlineAt: string | null
  notBefore: string | null
  dependsOn: string[]
  goalId: string | null
  triggerEventId: string | null
  externalItemId: string | null
  status: TaskStatus
  tags: string[]
  sourceUrl: string | null
  ownerId: string | null
  createdById: string
  createdAt: string
  completedAt: string | null
  /** Only on create, when it was planned at once (planNow or pinAt). */
  undo?: UndoOffer | null
  /** Given to someone with planNow, and it can't be done in its time frame: the choice is yours. */
  doesntFit?: DoesntFit | null
}

export interface TaskFields {
  title: string
  notes?: string | null
  timeClass?: TimeClass
  horizon?: Horizon
  rank?: number
  rankPinned?: boolean
  effortSeconds?: number | null
  managerEffortSeconds?: number | null
  minBlockMinutes?: number
  splittable?: boolean
  contextId?: string | null
  targetAt?: string | null
  deadlineAt?: string | null
  notBefore?: string | null
  dependsOn?: string[]
  goalId?: string | null
  externalItemId?: string | null
  tags?: string[]
  sourceUrl?: string | null
}

/**
 * pinAt: put it on your calendar at that start, pinned, for its whole effort. When that overlaps a meeting, time off or
 * a pinned block the answer is 409 with { overlaps } (ApiError.body), unless pinAnyway.
 */
export interface NewTask extends TaskFields {
  unassigned?: boolean
  ownerId?: string
  pinAt?: string
  pinAnyway?: boolean
  /** Plan it before answering, so the answer says what moved and can be undone. */
  planNow?: boolean
}

/** The latest run of your coding agents on a task (issue #142). */
export interface TaskRowAgent {
  state: 'working' | 'idle' | 'finished'
  client: string | null
  repo: string
  lastSeenAt: string
  finishedAt: string | null
  pullRequestUrl: string | null
}

/**
 * The last thing that happened to a task: a history kind ("created", "completed", "missed", "waiting"…) or "agent", and who
 * did it: you, your agent, Kept (the planner) or a person, with their name.
 */
export interface TaskRowActivity {
  at: string
  kind: string
  by: 'you' | 'agent' | 'kept' | 'person'
  name: string | null
}

/**
 * A row of the tasks table (GET /api/tasks/table): the task, whose it is, where it came from, when it's next on their plan,
 * its agent and last activity.
 */
export interface TaskRow {
  id: string
  title: string
  owner: { id: string; name: string }
  status: TaskStatus
  timeClass: TimeClass
  horizon: Horizon
  deadlineAt: string | null
  targetAt: string | null
  waitingUntil: string | null
  /** Someone gave it to its owner and they haven't accepted it yet. */
  awaitingReply: boolean
  sources: Source[]
  /** The start of its next block on its owner's plan; null when it has none. */
  plannedAt: string | null
  agent: TaskRowAgent | null
  activity: TaskRowActivity
  createdAt: string
  completedAt: string | null
}

export const tasksApi = {
  list: (scope: 'mine' | 'unassigned' | 'all' = 'mine', status?: TaskStatus | 'all') => request<Task[]>('GET', `/api/tasks${query({ scope, status })}`),
  get: (id: string) => request<Task>('GET', `/api/tasks/${id}`),
  create: (body: NewTask) => request<Task>('POST', '/api/tasks', body),
  update: (id: string, body: TaskFields) => request<Task>('PUT', `/api/tasks/${id}`, body),
  setStatus: (id: string, status: TaskStatus, reason?: string) => request<Task>('POST', `/api/tasks/${id}/status`, { status, reason }),
  claim: (id: string) => request<Task>('POST', `/api/tasks/${id}/claim`),
  /**
   * The tasks on All work: open and waiting ones, and those closed in the last 30 days. Yours ("me"), or for a manager
   * everyone they manage ("all"), one of their teams or one of their people (an id).
   */
  table: (who = 'me') => request<TaskRow[]>('GET', `/api/tasks/table${query({ who: who === 'me' ? undefined : who })}`),
}
