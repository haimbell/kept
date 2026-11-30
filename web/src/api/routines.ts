import { request } from './http'
import type { Weekday } from './member'

export type Cadence = 'monthly' | 'weekly'
export type RoutineState = 'proposed' | 'active' | 'paused' | 'stopped' | 'declined'
export type CycleOutcome = 'open' | 'done' | 'doneLate' | 'overdue' | 'dropped'

/** One cycle's task: the day it is really due ("yyyy-MM-dd", moved onto the owner's working days), the nominal day it is the cycle of, and how it went. */
export interface RoutineCycle {
  due: string
  cycle: string
  taskId: string
  outcome: CycleOutcome
  deadlineAt: string
  completedAt: string | null
}

/** Work that comes back monthly or weekly with a due day. Cycles: the latest, newest first. */
export interface Routine {
  id: string
  title: string
  notes: string | null
  cadence: Cadence
  dayOfMonth: number | null
  weekday: Weekday | null
  leadDays: number
  effortMinutes: number
  ownerEffortMinutes: number | null
  state: RoutineState
  ownerId: string
  owner: string
  createdById: string
  /** Who set it up, when that is someone else (the owner's manager). */
  from: string | null
  /** You may edit, pause and stop it: you set it up, you manage the owner, or you are an admin (never the owner of one given to them). */
  canChange: boolean
  nextDue: string | null
  nextAppears: string | null
  cycles: RoutineCycle[]
}

/** What the creator sets. leadDays left out: 3 monthly, 1 weekly. ownerId: someone you manage, or yourself. */
export interface RoutineInput {
  title: string
  cadence: Cadence
  dayOfMonth?: number | null
  weekday?: Weekday | null
  leadDays?: number
  effortMinutes: number
  notes?: string | null
  ownerId?: string
}

/** Routines (design: Person page and Week, plus Needs attention for accepting one). */
export const routinesApi = {
  mine: () => request<Routine[]>('GET', '/api/routines'),
  ofPerson: (userId: string) => request<Routine[]>('GET', `/api/people/${userId}/routines`),
  create: (input: RoutineInput) => request<Routine>('POST', '/api/routines', input),
  update: (id: string, input: RoutineInput) => request<Routine>('PUT', `/api/routines/${id}`, input),
  pause: (id: string) => request<Routine>('POST', `/api/routines/${id}/pause`),
  resume: (id: string) => request<Routine>('POST', `/api/routines/${id}/resume`),
  stop: (id: string) => request<Routine>('DELETE', `/api/routines/${id}`),
  accept: (id: string, estimateMinutes?: number) => request<Routine>('POST', `/api/routines/${id}/accept`, { estimateMinutes }),
  decline: (id: string) => request<void>('POST', `/api/routines/${id}/decline`),
}
