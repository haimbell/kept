import { request } from './http'

export interface AttentionCount {
  total: number
  toAccept: number
  unassigned: number
  missed: number
}

export const attentionApi = {
  count: () => request<AttentionCount>('GET', '/api/attention/count'),
}
