import { request, query } from './http'
import type { Horizon, TimeClass } from './tasks'

export interface Span {
  start: string
  end: string
}

/** 'note' is an all-day event that doesn't block the day (a birthday, a WFH note); 'leave' and 'holiday' do. */
export type EventKind = 'meeting' | 'leave' | 'holiday' | 'note'
export type Audience = 'none' | 'internal' | 'client'

export interface CalendarEventView extends Span {
  id: string
  title: string
  allDay: boolean
  kind: EventKind
  fixed: boolean
  audience: Audience
  lateness: 'lateIsOk' | 'beOnTime'
  url: string | null
  /** For an all-day event: null follows the calendar (only out of office blocks), true or false is the person's own choice. */
  blocksOverride: boolean | null
}

/** Where a task came from: jira/github (label = key), email, webhook, person (label = name), recurring, link. */
export interface Source {
  kind: string
  label: string | null
  url: string | null
  /** The person's label of the account it came through ("Work", "Personal"), when they have several. */
  account?: string | null
}

export interface BlockTask {
  id: string
  title: string
  timeClass: TimeClass
  horizon: Horizon
  rank: number
  tags: string[]
  sources: Source[]
  targetAt: string | null
  deadlineAt: string | null
  context: string | null
  effortSeconds: number
  goalId: string | null
  /** Waiting for your reply: its time is held tentatively (drawn dashed, "waiting for you"). */
  waiting?: boolean
  /** A past block of your work that is done (a ticket that left "on us" in Twenty is done at the time it left). */
  done?: boolean
}

export interface BlockRecurring {
  id: string
  title: string
  minMinutes: number
  targetMinutes: number
  maxMinutes: number
  plannedMinutes: number
  tags: string[]
}

export type BlockType = 'deadline' | 'focus' | 'recurring'

/** Something a pinned block sits on: a meeting, time off, a holiday, or another pinned block. */
export interface Overlap extends Span {
  kind: 'meeting' | 'leave' | 'holiday' | 'block'
  id: string
  title: string
}

export interface Block extends Span {
  id: string | null
  blockType: BlockType
  pinned: boolean
  part: number
  partCount: number
  task: BlockTask | null
  recurring: BlockRecurring | null
  /** What this pinned block sits on (empty when nothing). */
  overlaps?: Overlap[]
  /** How far along its task is, on a manager's view of someone's plan only (GET /api/people/{id}/plan); else absent or null. */
  state?: WorkState | null
}

/** done; started: open, with a block that began before now or time tracked; notStarted. */
export type WorkState = 'done' | 'started' | 'notStarted'

export type ShoulderKind = 'switch' | 'prep' | 'wrapUp'

export interface Shoulder extends Span {
  kind: ShoulderKind
  minutes: number
  context: string | null
}

export interface ConstantRoom extends Span {
  id: string
  /** Only ever sent to the owner. */
  name: string | null
  minutes: number
  fullRoom: boolean
  setByManager: boolean
  /** You moved it on this day only. */
  moved?: boolean
}

export interface DaySummary {
  workingMinutes: number
  availableMinutes: number
  meetingMinutes: number
  taskMinutes: number
  plannedMinutes: number
  shoulderMinutes: number
  switchCount: number
  switchMinutes: number
  prepMinutes: number
  wrapUpMinutes: number
  actualMinutes: number
  freeMinutes: number
  constantMinutes: number
}

export interface NowView extends Span {
  kind: 'block' | 'meeting' | 'constant' | 'free'
  id: string | null
  title: string | null
}

export type MoveKind = 'added' | 'moved' | 'split' | 'shrunk' | 'unscheduled'
export type MoveCause = 'higherPriority' | 'deadlineWork' | 'calendarEvent' | 'constant' | 'effortChanged' | 'noRoom' | 'new' | 'reshuffled'

export interface Move {
  taskId: string | null
  recurringId: string | null
  title: string
  kind: MoveKind
  cause: MoveCause
  causeTaskId: string | null
  causeTitle: string | null
  before: Span[]
  after: Span[]
}

export interface PlanReport {
  notFitted: { taskId: string | null; recurringId: string | null; title: string; missingMinutes: number; reason: 'noRoom' | 'waitingOnDependency' | 'roomKeptForRecurring' }[]
  atRisk: { taskId: string; title: string; kind: 'pastTarget' | 'pastDeadline' | 'notPlaced'; plannedEnd: string | null; targetAt: string | null; deadlineAt: string | null }[]
  switchCount: number
  moves: Move[]
  recurringBelowMinimum: string[]
}

export interface DayView {
  date: string
  timeZone: string
  dayStart: string
  dayEnd: string
  workingHours: Span[]
  events: CalendarEventView[]
  blocks: Block[]
  shoulders: Shoulder[]
  constants: ConstantRoom[]
  free: Span[]
  summary: DaySummary
  now: NowView | null
  /** Present on /api/day and replan; null on each day of /api/week (the week has one report). */
  report: PlanReport | null
  /** Only on replan: what it did, counted over the week. */
  replan?: ReplanSummary | null
}

/** What "Replan week" did: tasks moved, newly placed, not fitting this week, and what it had to work with. */
export interface ReplanSummary {
  openTasks: number
  recurring: number
  moved: number
  placed: number
  didNotFit: number
  pinned: number
}

/** A block's new place: pinned keeps it exactly there; false hands it back to Kept. */
export interface BlockEdit {
  start: string
  end: string
  pinned: boolean
}

/**
 * With the answer to a change: undo it by id. moved: how many other blocks it moved. pushedEarlier: how many an earlier change
 * of the same task moved that can still go back on their own (earlierId, with onlyPushed).
 */
export interface UndoOffer {
  id: string
  moved: number
  earlierId: string | null
  pushedEarlier: number
}

/** What stayed, and why: its old time is taken or has passed, or it was changed or started since. */
export interface UndoLeft {
  title: string | null
  recurring: boolean
  why: 'taken' | 'passed' | 'movedByHand' | 'started'
}

export interface UndoResult {
  title: string | null
  dropped: boolean
  subjectBack: boolean
  putBack: number
  left: UndoLeft[]
}

export interface WeekView {
  start: string
  timeZone: string
  days: DayView[]
  report: PlanReport
}

export interface FitRequest {
  title?: string
  effortSeconds: number
  userId?: string
  date?: string
  timeClass?: TimeClass
  horizon?: Horizon
  rank?: number
  minBlockMinutes?: number
  splittable?: boolean
  contextId?: string
  targetAt?: string
  deadlineAt?: string
  notBefore?: string
}

export interface FitView {
  fits: boolean
  placement: Span[]
  missingMinutes: number
  risk: 'pastTarget' | 'pastDeadline' | 'notPlaced' | null
  /** title is null for someone else's task the caller may not see by name. */
  moves: { taskId: string | null; title: string | null; kind: MoveKind; cause: MoveCause; before: Span[]; after: Span[] }[]
}

export const planApi = {
  day: (date?: string) => request<DayView>('GET', `/api/day${query({ date })}`),
  week: (start?: string) => request<WeekView>('GET', `/api/week${query({ start })}`),
  replan: (body: { date?: string; interrupt?: boolean } = {}) => request<DayView>('POST', '/api/plan/replan', body),
  /**
   * Move or resize one of your blocks. Resizing a task's only block sets its estimate (effortSeconds in the answer);
   * overlaps says what a pinned block now sits on (allowed, but worth saying).
   */
  editBlock: (id: string, body: BlockEdit) =>
    request<{ id: string; start: string; end: string; pinned: boolean; effortSeconds: number | null; overlaps?: Overlap[]; undo?: UndoOffer | null }>('PUT', `/api/plan/blocks/${id}`, body),
  /** Puts back a change from the last 24 hours with everything it pushed aside; onlyPushed leaves the changed task where it is now. */
  undoChange: (id: string, onlyPushed = false) => request<UndoResult>('POST', `/api/plan/changes/${id}/undo`, { onlyPushed }),
  fit: (body: FitRequest) => request<FitView>('POST', '/api/plan/fit', body),
  /**
   * Whether one of your all-day events blocks the day: true or false overrides the calendar, null goes back to it.
   * 404 when it isn't yours, 400 when it isn't all day. Reload the plan afterwards; free time changes.
   */
  setEventBlocks: (id: string, blocks: boolean | null) => request<void>('PUT', `/api/calendar-events/${id}/blocks`, { blocks }),
}
