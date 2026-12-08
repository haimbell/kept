import { request } from './http'
import type { SourceChip } from './incoming'

/** The morning cleanup: the person's open tasks past their deadline, to settle one pick each. */
export type CleanupAnswer = 'done' | 'stillOn' | 'waiting' | 'notRelevant'

export interface CleanupTask {
  id: string
  title: string
  deadlineAt: string
  source: SourceChip | null
}

/** A ticket task Kept closed itself because Twenty already has the ticket solved or closed. */
export interface CleanupClosed {
  id: string
  title: string
  source: SourceChip | null
}

export interface Cleanup {
  timeZone: string
  tasks: CleanupTask[]
  closed: CleanupClosed[]
  /** The person's next working days (yyyy-MM-dd), to pick from for "Still on it" and "Waiting on someone". */
  days: string[]
}

export interface CleanupPick {
  taskId: string
  answer: CleanupAnswer
  /** For stillOn: the new day. For waiting: the day to check back. */
  day?: string
}

export interface CleanupResult {
  done: number
  moved: number
  waiting: number
  dropped: number
  skipped: number
}

export const cleanupApi = {
  get: () => request<Cleanup>('GET', '/api/cleanup'),
  /** Applies the answers and rebuilds the plan once. Tasks with no answer stay as they are and come back tomorrow. */
  apply: (answers: CleanupPick[]) => request<CleanupResult>('POST', '/api/cleanup', { answers }),
}
