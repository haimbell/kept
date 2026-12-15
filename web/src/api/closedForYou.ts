import { request } from './http'

/** A task Kept closed in the last 24 hours because GitHub says the work is finished: its PR merged, or its issue closed as completed (#192). */
export interface ClosedForYou {
  id: string
  title: string
  /** The issue or PR on GitHub. */
  url: string | null
  closedAs: 'merged' | 'completed'
  /** When Kept closed it. */
  closedAt: string
}

export const closedForYouApi = {
  /** What Kept closed in the last 24 hours. */
  today: () => request<{ items: ClosedForYou[] }>('GET', '/api/github/closed'),
  /** Opens the task again as it was before Kept closed it; Kept won't suggest it done again. */
  undo: (taskId: string) => request<void>('POST', `/api/github/closed/${taskId}/undo`),
}
