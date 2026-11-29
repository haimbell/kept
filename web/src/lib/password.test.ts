import { describe, expect, it } from 'vitest'
import type { CurrentUser } from '../api/auth'
import { passwordRedirect } from './password'

const user = (mustChangePassword: boolean): CurrentUser => ({
  id: 'u', displayName: 'Noa Peretz', email: 'noa@halden.example', language: 'en', timeZone: 'Asia/Jerusalem', roles: ['member'],
  org: { id: 'o', name: 'Halden', mode: 'organisation' }, jobRole: null, teams: [],
  setup: { step: null, template: null, completedAt: null }, mustChangePassword,
})
const to = (name: string, fullPath: string, query: Record<string, unknown> = {}) => ({ name, fullPath, query })

describe('passwordRedirect', () => {
  it('lets everyone else go where they were going', () => {
    expect(passwordRedirect(null, to('today', '/today'))).toBeNull()
    expect(passwordRedirect(user(false), to('settings-hours', '/settings/hours'))).toBeNull()
  })

  it('holds a one-time password at the password screen, remembering the page', () => {
    expect(passwordRedirect(user(true), to('today', '/today'))).toEqual({ name: 'password', query: {} })
    expect(passwordRedirect(user(true), to('settings-hours', '/settings/hours'))).toEqual({ name: 'password', query: { next: '/settings/hours' } })
    expect(passwordRedirect(user(true), to('setup-step', '/setup/week'))).toEqual({ name: 'password', query: { next: '/setup/week' } })
    expect(passwordRedirect(user(true), to('password', '/password'))).toBeNull()
  })

  it('keeps a sign-in’s own next, local paths only', () => {
    expect(passwordRedirect(user(true), to('login', '/login?next=/team', { next: '/team' }))).toEqual({ name: 'password', query: { next: '/team' } })
    expect(passwordRedirect(user(true), to('login', '/login', { next: '//evil.example' }))).toEqual({ name: 'password', query: {} })
  })
})
