import type { FeedbackResult } from './incoming'
import type { Routine } from './routines'
import { query, request } from './http'
import type { Horizon, Task, TimeClass, TaskStatus } from './tasks'
import type { MoveKind, Source, Span, UndoOffer } from './plan'

/** The member screens' API: the task panel and its actions, commitments, Needs attention, constants, hours, contexts. */

export type PlanEventKind =
  | 'created' | 'updated' | 'claimed' | 'completed' | 'reopened' | 'dropped' | 'scheduled' | 'moved' | 'movedPastWindow'
  | 'split' | 'shrunk' | 'unscheduled' | 'missed' | 'escalated' | 'started' | 'notDone' | 'committed' | 'declined' | 'cantByThen' | 'reprioritised' | 'undone'

export type MoveReasonCode = 'outOfOffice' | 'waitingOnSomeone' | 'agreedWithManager' | 'other'
export const moveReasonCodes: MoveReasonCode[] = ['outOfOffice', 'waitingOnSomeone', 'agreedWithManager', 'other']

export interface PolicyRef {
  id: string
  name: string
  targetMinutes: number
  deadlineMinutes: number
}

export interface TriggerRef {
  source: 'mailbox' | 'sharedInbox' | 'webhook' | 'slack' | string
  summary: string | null
  url: string | null
  clientTier: string | null
  occurredAt: string
  detectedAt: string
}

export interface CommitmentRef {
  id: string
  dueAt: string
  estimateSeconds: number
  state: 'open' | 'kept' | 'missed' | 'renegotiated'
}

export interface HistoryEntry {
  kind: PlanEventKind
  at: string
  /** Null when Kept did it. */
  actor: string | null
  byMe: boolean
  changed: string[]
  reasonCode: MoveReasonCode | null
  reason: string | null
  causeTitle: string | null
  after: Span[]
}

export interface Why {
  rule: 'deadline' | 'pinned' | 'notBefore' | 'rank'
  lastKind: PlanEventKind | null
  causeTitle: string | null
  pushed: { taskId: string; title: string; kind: PlanEventKind; after: Span[] }[]
}

export interface TaskPanel {
  id: string
  title: string
  notes: string | null
  status: TaskStatus
  timeClass: TimeClass
  horizon: Horizon
  rank: number
  tags: string[]
  sources: Source[]
  trigger: TriggerRef | null
  policy: PolicyRef | null
  targetAt: string | null
  deadlineAt: string | null
  /** Where the company's window ends: moving past it needs a reason. Null: no window. */
  windowEnd: string | null
  commitment: CommitmentRef | null
  effortSeconds: number | null
  managerEffortSeconds: number | null
  hintEffortSeconds: number | null
  effectiveEffortSeconds: number
  remainingMinutes: number
  minBlockMinutes: number
  splittable: boolean
  context: string | null
  planned: Span[]
  why: Why | null
  history: HistoryEntry[]
  startedAt: string | null
  mine: boolean
  canEdit: boolean
  /** An AI provider is set up, so a recap can be built on request. */
  recapAvailable: boolean
  /** The client it is about: from the CRM record it links to, else its sender's company. */
  client?: TaskClient | null
  /** Every place it lives, once each (thread, issue, PR, CRM record, link). */
  links?: TaskLink[]
  /** Who sent it, asked for it, does it, waits on it. */
  people?: TaskPerson[]
  /** Yours, with a source Kept can read live: GET /details has something to show. */
  detailsAvailable?: boolean
  /** Someone gave it to you and it waits for your reply: its time is held tentatively. */
  waiting?: boolean
  /** Yours, open, and it came from your tools (not a response policy): offer Not relevant. */
  canDismiss?: boolean
  /** How it got here: mcp (a chat assistant added it), trigger, connector, routine or app. */
  origin?: 'mcp' | 'trigger' | 'connector' | 'routine' | 'app'
  createdAt?: string | null
  /** Who added it, when it wasn't you. */
  createdBy?: string | null
  /** Coding agents' runs on it: still going, or finished in the last week (your review). */
  agents?: AgentRun[]
}

/** A coding agent's run on a task. Idle: not heard from for 15 minutes. Finished: its part is done, the task waits for your review. */
export interface AgentRun {
  id: string
  repo: string
  branch: string
  /** The GitHub issue or PR, "owner/repo#45". */
  thread: string | null
  client: string | null
  state: 'working' | 'idle' | 'finished'
  startedAt: string
  lastSeenAt: string
  finishedAt: string | null
  summary: string | null
  pullRequestUrl: string | null
}

export type TierSource = 'none' | 'rule' | 'crm' | 'kept'

export interface TaskClient {
  name: string
  domain: string | null
  tier: string | null
  tierSource: TierSource
  ownerName: string | null
  /** The latest email from this client Kept saw; null when none. */
  lastContactAt: string | null
  /** The record in the CRM. */
  url: string | null
  contact: string | null
}

export interface TaskLink {
  /** Picks the icon: gmail, slack, github, jira, twenty, confluence, webhook, link… */
  provider: string
  label: string
  url: string
}

export type PersonRole = 'from' | 'requester' | 'assignee' | 'waiting' | 'owner'

export interface TaskPerson {
  role: PersonRole
  name: string
  detail: string | null
}

/** live: read just now; stored: what Kept keeps (no live reader or no token); failed: the live read failed. */
export type SourceStatus = 'live' | 'stored' | 'failed'
export type SourceKind = 'email' | 'message' | 'issue' | 'pullRequest' | 'page' | 'task' | 'company' | 'ticket' | 'link'

/** One source item, as GET /api/tasks/{id}/details reads it. Outside text: shown as text, never as HTML. */
export interface SourceContent {
  provider: string
  kind: SourceKind
  status: SourceStatus
  title: string | null
  state: string | null
  from: string | null
  at: string | null
  text: string | null
  url: string | null
  channel: string | null
  labels: string[] | null
  assignees: string[] | null
  review: 'approved' | 'changesRequested' | 'commented' | 'waiting' | null
  reviewers: string[] | null
  replies: number | null
  fields: { label: string; value: string }[] | null
}

export interface TaskDetails {
  taskId: string
  readAt: string
  sources: SourceContent[]
}

/** Your recurring work: its weekly budget, and what it is for. */
export interface RecurringView {
  id: string
  title: string
  cadence: 'weekly' | 'monthly'
  minMinutes: number
  targetMinutes: number
  maxMinutes: number
  note: string | null
  link: string | null
}

export interface ItemDetails {
  note: string | null
  link: string | null
}

export interface MoveRequest {
  start: string
  minutes?: number
  reasonCode?: MoveReasonCode
  note?: string
}

export interface FitSummary {
  fits: boolean
  placement: Span[]
  missingMinutes: number
  risk: 'pastTarget' | 'pastDeadline' | 'notPlaced' | null
  moves: { taskId: string | null; title: string | null; kind: MoveKind; before: Span[]; after: Span[] }[]
}

export interface AttentionTask {
  id: string
  title: string
  horizon: Horizon
  rank: number
  tags: string[]
  effectiveEffortSeconds: number
  managerEffortSeconds: number | null
  targetAt: string | null
  deadlineAt: string | null
  trigger: TriggerRef | null
  policy: PolicyRef | null
}

/** Work you gave someone that can't be done in its time frame: why, and the first date that works. Days are theirs (timeZone). */
export interface DoesntFit {
  id: string
  taskId: string
  title: string
  personId: string
  person: string
  frame: 'today' | 'thisWeek' | 'by'
  frameEnd: string
  reason: 'noRoom' | 'away'
  /** yyyy-MM-dd: the first day they work again, when time off is the reason. */
  awayUntil: string | null
  suggested: Span | null
  timeZone: string
  at: string
}

export type DoesntFitAnswer = { answer: 'planThen' } | { answer: 'pickDate'; date: string } | { answer: 'giveTo'; personId: string }

export interface AttentionList {
  unassigned: { task: AttentionTask; fit: FitSummary | null }[]
  /**
   * held: the time Kept holds for it, tentatively, until you reply (Accept takes it). source: a source asked instead of
   * a person ("Fireflies · Weekly catch-up"); answered with Accept, Pick a time or Not relevant.
   */
  toAccept: { task: AttentionTask; from: string | null; fit: FitSummary | null; held?: Span[]; source?: string | null }[]
  /** placed: where the plan already has the rest of it, from now ("Kept moved it to 14:15"); fit is then null. */
  missed: { commitmentId: string; task: AttentionTask; dueAt: string; fit: FitSummary | null; placed?: Span[] }[]
  team: {
    planEventId: string
    kind: 'movedPastWindow' | 'missed' | 'cantByThen'
    taskId: string
    taskTitle: string
    userId: string
    person: string
    reasonCode: MoveReasonCode | null
    reason: string | null
    after: Span[]
    at: string
  }[]
  handledToday: { taskId: string; title: string; kind: PlanEventKind; at: string }[]
  /** Routines a manager gave you, to accept once. */
  routines: Routine[]
  doesntFit?: DoesntFit[]
}

export type Weekday = 'sunday' | 'monday' | 'tuesday' | 'wednesday' | 'thursday' | 'friday' | 'saturday'
export const weekdays: Weekday[] = ['monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday', 'sunday']
export type ConstantVisibility = 'name' | 'unnamed' | 'busy'

/** Your own constant. No timestamps, by design. Times are "HH:mm:ss". */
export interface ConstantView {
  id: string
  name: string
  days: Weekday[]
  durationMinutes: number
  windowStart: string | null
  windowEnd: string | null
  managerSees: ConstantVisibility
  /** The one day you skip it ("not today"), "yyyy-MM-dd", today or later; null when none. */
  skippedOn: string | null
  /** What it is for, and a link that goes with it. Set with setConstantDetails. */
  note?: string | null
  link?: string | null
  /** Days, today or later, it sits somewhere else (a drag on the calendar). Start is "HH:mm:ss". */
  moved: ConstantDay[]
}

/** One day a constant sits somewhere else: from start ("HH:mm:ss"), for durationMinutes. */
export interface ConstantDay {
  date: string
  start: string
  durationMinutes: number
}

export interface TeamConstantView {
  id: string
  name: string
  days: Weekday[]
  durationMinutes: number
  windowStart: string | null
  windowEnd: string | null
  team: string
  setBy: string | null
  note?: string | null
  link?: string | null
}

export type ConstantFields = Omit<ConstantView, 'id' | 'skippedOn' | 'moved' | 'note' | 'link'>

export interface WorkingPeriod {
  day: Weekday
  start: string
  end: string
}

export interface ContextView {
  id: string
  name: string
  switchCostMinutes: number
  mySwitchCostMinutes: number | null
}

export const memberApi = {
  panel: (id: string) => request<TaskPanel>('GET', `/api/tasks/${id}/panel`),
  details: (id: string) => request<TaskDetails>('GET', `/api/tasks/${id}/details`),
  recurring: () => request<RecurringView[]>('GET', '/api/recurring'),
  setRecurringDetails: (id: string, body: ItemDetails) => request<RecurringView>('PUT', `/api/recurring/${id}/details`, body),
  removeRecurring: (id: string) => request<void>('DELETE', `/api/recurring/${id}`),
  setConstantDetails: (id: string, body: ItemDetails) => request<ConstantView>('PUT', `/api/constants/${id}/details`, body),
  start: (id: string) => request<{ startedAt: string }>('POST', `/api/tasks/${id}/start`),
  done: (id: string) => request<Task>('POST', `/api/tasks/${id}/done`),
  notDone: (id: string) => request<Task>('POST', `/api/tasks/${id}/not-done`),
  /** Drops a task that came from your tools; similar: also ignore things like it from now on. */
  notRelevant: (id: string, similar: boolean) => request<FeedbackResult>('POST', `/api/tasks/${id}/not-relevant`, { similar }),
  move: (id: string, body: MoveRequest) => request<{ pastWindow: boolean; windowEnd: string | null; placed: Span; undo?: UndoOffer | null }>('POST', `/api/tasks/${id}/move`, body),
  setTags: (id: string, tags: string[]) => request<{ tags: string[] }>('PUT', `/api/tasks/${id}/tags`, { tags }),
  setNotes: (id: string, notes: string | null) => request<{ notes: string | null }>('PUT', `/api/tasks/${id}/notes`, { notes }),

  /** Accept (at the time Kept holds or proposes) or, with start, "Pick a time": it moves there and is due when it ends. */
  commit: (id: string, dueAt: string, estimateSeconds?: number, picked = false, start?: string) =>
    request<CommitmentRef>('POST', `/api/tasks/${id}/commit`, { dueAt, estimateSeconds, picked, start }),
  /** Can't by then: the reason goes to your manager, the task back to whoever gave it. */
  cantByThen: (id: string, reason: string) => request<void>('POST', `/api/tasks/${id}/cant-by-then`, { reason }),
  /** You opened a task waiting for your reply (from its push, or in Kept): logged for your manager, clears nothing. */
  seen: (id: string, via: 'push' | 'app') => request<void>('POST', `/api/tasks/${id}/seen`, { via }),
  decline: (id: string, note?: string) => request<void>('POST', `/api/tasks/${id}/decline`, { note }),
  reschedule: (commitmentId: string, dueAt: string, note?: string) => request<CommitmentRef>('POST', `/api/commitments/${commitmentId}/reschedule`, { dueAt, note }),
  commitmentSummary: (start?: string) => request<{ kept: number; due: number; pastWindowTaskIds: string[] }>('GET', `/api/commitments/summary${query({ start })}`),

  attention: () => request<AttentionList>('GET', '/api/attention'),
  claim: (id: string) => request<FitSummary>('POST', `/api/attention/missions/${id}/claim`),
  answerDoesntFit: (id: string, answer: DoesntFitAnswer) =>
    request<{ placed: Span[]; stillDoesntFit: DoesntFit | null }>('POST', `/api/attention/doesnt-fit/${id}`, answer),
  dismiss: (target: { workItemId?: string; planEventId?: string }) => request<void>('POST', '/api/attention/dismiss', target),

  constants: () => request<{ mine: ConstantView[]; team: TeamConstantView[] }>('GET', '/api/constants'),
  addConstant: (body: ConstantFields) => request<ConstantView>('POST', '/api/constants', body),
  updateConstant: (id: string, body: ConstantFields) => request<ConstantView>('PUT', `/api/constants/${id}`, body),
  removeConstant: (id: string) => request<void>('DELETE', `/api/constants/${id}`),
  /** Skip one of your own constants on one day (today, or up to two weeks ahead); replaces any earlier skip. */
  skipConstant: (id: string, date: string) => request<ConstantView>('POST', `/api/constants/${id}/skip`, { date }),
  unskipConstant: (id: string) => request<ConstantView>('DELETE', `/api/constants/${id}/skip`),
  /** Move one of your own constants on one day only (today, or up to two weeks ahead); replaces that day's earlier move. */
  moveConstantDay: (id: string, date: string, body: { start: string; durationMinutes: number }) => request<ConstantView>('PUT', `/api/constants/${id}/days/${date}`, body),
  /** Put it back where it usually is on that day. */
  resetConstantDay: (id: string, date: string) => request<ConstantView>('DELETE', `/api/constants/${id}/days/${date}`),

  workingHours: () => request<{ periods: WorkingPeriod[]; isDefault: boolean }>('GET', '/api/working-hours'),
  setWorkingHours: (periods: WorkingPeriod[]) => request<{ periods: WorkingPeriod[]; isDefault: boolean }>('PUT', '/api/working-hours', { periods }),
  contexts: () => request<ContextView[]>('GET', '/api/contexts'),
  setMySwitchCost: (id: string, switchCostMinutes: number | null) => request<ContextView>('PUT', `/api/contexts/${id}/mine`, { switchCostMinutes }),

  /**
   * Seam for the AI slice: builds a fresh recap of one task on request. Agent D owns the endpoint; the panel
   * only offers it when recapAvailable is true.
   */
  recap: (id: string) => request<{ builtAt: string; points: { text: string; kind?: 'promised' | 'open' | null; sourceUrl?: string | null }[]; sources: { label: string; url: string | null }[] }>('POST', `/api/tasks/${id}/recap`),
}
