import { query, request } from './http'

export type SearchType = 'task' | 'goal' | 'policy' | 'person' | 'ticket' | 'history'
export type SearchFilter = 'all' | 'goals' | 'tasks' | 'history' | 'tickets' | 'people' | 'policies'

/** One result; which fields are set depends on the type. External: the title was written outside Kept. */
export interface SearchHit {
  type: SearchType
  id: string
  title: string
  language: string
  score: number
  owner: string | null
  at: string | null
  status: string | null
  provider: string | null
  externalId: string | null
  url: string | null
  external: boolean
  reason: string | null
  taskId: string | null
  detail: string | null
}

export interface SearchResult {
  query: string
  semantic: boolean
  hits: SearchHit[]
}

export const searchApi = {
  search: (q: string, type: SearchFilter = 'all', limit = 30) =>
    request<SearchResult>('GET', `/api/search${query({ q, type: type === 'all' ? undefined : type, limit })}`),
}
