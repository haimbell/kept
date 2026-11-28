import { query, request } from './http'

export type TaskStatus = 'open' | 'done' | 'dropped'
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

export interface NewTask extends TaskFields {
  unassigned?: boolean
  ownerId?: string
}

export const tasksApi = {
  list: (scope: 'mine' | 'unassigned' | 'all' = 'mine', status?: TaskStatus | 'all') => request<Task[]>('GET', `/api/tasks${query({ scope, status })}`),
  get: (id: string) => request<Task>('GET', `/api/tasks/${id}`),
  create: (body: NewTask) => request<Task>('POST', '/api/tasks', body),
  update: (id: string, body: TaskFields) => request<Task>('PUT', `/api/tasks/${id}`, body),
  setStatus: (id: string, status: TaskStatus, reason?: string) => request<Task>('POST', `/api/tasks/${id}/status`, { status, reason }),
  claim: (id: string) => request<Task>('POST', `/api/tasks/${id}/claim`),
}
