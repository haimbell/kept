export interface CurrentUser {
  id: string
  displayName: string
  email: string
  language: 'en' | 'he'
  timeZone: string
  roles: string[]
  org: { id: string; name: string; mode: 'organisation' | 'solo' }
}

export interface SetupRequest {
  orgName: string
  mode: 'organisation' | 'solo'
  displayName: string
  email: string
  password: string
  language: string
  timeZone: string
}

export type TaskStatus = 'open' | 'done' | 'dropped'

export interface Task {
  id: string
  title: string
  notes: string | null
  priority: number
  effortSeconds: number
  dueAt: string | null
  status: TaskStatus
  tags: string[]
  sourceUrl: string | null
  ownerId: string | null
  createdAt: string
  completedAt: string | null
}

export interface NewTask {
  title: string
  priority?: number
  effortSeconds?: number
  dueAt?: string | null
  tags?: string[]
  sourceUrl?: string | null
  unassigned?: boolean
}

export class ApiError extends Error {
  constructor(
    readonly status: number,
    readonly fieldErrors: Record<string, string[]> = {},
  ) {
    super(`API ${status}`)
  }
}

async function request<T>(method: string, path: string, body?: unknown): Promise<T> {
  const response = await fetch(path, {
    method,
    credentials: 'same-origin',
    headers: body === undefined ? {} : { 'Content-Type': 'application/json' },
    body: body === undefined ? undefined : JSON.stringify(body),
  })
  if (!response.ok) {
    const problem = response.headers.get('content-type')?.includes('json') ? await response.json() : {}
    throw new ApiError(response.status, problem.errors ?? {})
  }
  return response.status === 204 ? (undefined as T) : ((await response.json()) as T)
}

export const api = {
  setupStatus: () => request<{ needsSetup: boolean }>('GET', '/api/setup'),
  setup: (body: SetupRequest) => request<CurrentUser>('POST', '/api/setup', body),
  login: (email: string, password: string) => request<CurrentUser>('POST', '/api/auth/login', { email, password }),
  logout: () => request<void>('POST', '/api/auth/logout'),
  me: () => request<CurrentUser>('GET', '/api/me'),
  tasks: (scope: 'mine' | 'unassigned' = 'mine') => request<Task[]>('GET', `/api/tasks?scope=${scope}`),
  createTask: (body: NewTask) => request<Task>('POST', '/api/tasks', body),
  setTaskStatus: (id: string, status: TaskStatus, reason?: string) => request<Task>('POST', `/api/tasks/${id}/status`, { status, reason }),
  claimTask: (id: string) => request<Task>('POST', `/api/tasks/${id}/claim`),
  providers: () => request<{ oidc: { name: string } | null }>('GET', '/api/auth/providers'),
}
