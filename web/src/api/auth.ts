import { request } from './http'
import type { SetupProgress } from './setup'

export interface TeamRef {
  id: string
  name: string
  isManager: boolean
}

export interface CurrentUser {
  id: string
  displayName: string
  email: string
  language: 'en' | 'he'
  timeZone: string
  roles: string[]
  org: { id: string; name: string; mode: 'organisation' | 'solo' }
  jobRole: string | null
  teams: TeamRef[]
  /** The setup wizard: where to resume, and whether it's finished. */
  setup: SetupProgress
  /** Signed in with an admin's one-time password: they set their own before anything else. */
  mustChangePassword: boolean
}

export const authApi = {
  login: (email: string, password: string) => request<CurrentUser>('POST', '/api/auth/login', { email, password }),
  logout: () => request<void>('POST', '/api/auth/logout'),
  me: () => request<CurrentUser>('GET', '/api/me'),
  changePassword: (currentPassword: string, newPassword: string) => request<CurrentUser>('POST', '/api/auth/password', { currentPassword, newPassword }),
  providers: () => request<{ oidc: { name: string } | null }>('GET', '/api/auth/providers'),
}

export const isManager = (user: CurrentUser | null) => !!user && (user.roles.includes('manager') || user.roles.includes('admin'))
export const isAdmin = (user: CurrentUser | null) => !!user && user.roles.includes('admin')
