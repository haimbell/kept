import { request } from './http'
import type { CurrentUser } from './auth'

export interface SetupRequest {
  orgName: string
  mode: 'organisation' | 'solo'
  displayName: string
  email: string
  password: string
  language: string
  timeZone: string
}

export const setupApi = {
  status: () => request<{ needsSetup: boolean }>('GET', '/api/setup'),
  setup: (body: SetupRequest) => request<CurrentUser>('POST', '/api/setup', body),
}
