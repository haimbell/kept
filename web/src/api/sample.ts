import { query, request } from './http'
import type { Provider } from './incoming'

/** What removing sample data deletes (preview) or deleted. */
export interface SampleCounts {
  connections: number
  signals: number
  tasks: number
  meetings: number
  clients: number
  alerts: number
  notifications: number
}

/** The person's sample data: which sample sources they have, and where a real one now sits beside a sample one. */
export interface SampleStatus {
  on: boolean
  providers: Provider[]
  /** Providers connected for real too: offer to remove the sample one. */
  replaced: Provider[]
  counts: SampleCounts
}

export const sampleApi = {
  status: () => request<SampleStatus>('GET', '/api/sample-data'),
  /** Connects sample Calendar, Gmail, Slack and GitHub for the person (and the org's sample CRM) and syncs them now. */
  start: () => request<SampleStatus>('POST', '/api/sample-data'),
  /** What remove would delete: all sample data, or one provider's. */
  preview: (provider?: Provider) => request<SampleCounts>('GET', `/api/sample-data/preview${query({ provider })}`),
  remove: (provider?: Provider) => request<SampleCounts>('DELETE', `/api/sample-data${query({ provider })}`),
}
