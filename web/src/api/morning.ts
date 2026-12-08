import { request } from './http'

/** Today's morning message: only what changed since the person last looked, or their first block. */
export interface MorningMessage {
  id: string
  date: string
  text: string
  changed: boolean
  /** Open tasks past their deadline, for the cleanup line ("Cleanup: 9 past their deadline"). 0 when there are none. */
  cleanup: number
}

export const morningApi = {
  /** Null when there is none today, or it was dismissed. */
  today: () => request<MorningMessage | undefined>('GET', '/api/morning').then((m) => m ?? null),
  dismiss: (id: string) => request<void>('POST', `/api/morning/${id}/dismiss`),
}
