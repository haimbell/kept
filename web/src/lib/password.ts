import type { CurrentUser } from '../api/auth'
import { safeNext } from './next'

/**
 * Where the router sends someone still on an admin's one-time password: the password screen, remembering where they
 * were going (a sign-in's own `?next=`, or the page itself; Today needs no `next`). Null when they may go on.
 */
export function passwordRedirect(user: CurrentUser | null, to: { name?: unknown; fullPath: string; query: Record<string, unknown> }) {
  if (!user?.mustChangePassword || to.name === 'password') return null
  const next = to.name === 'login' ? safeNext(to.query.next) : to.name === 'today' ? null : to.fullPath
  return { name: 'password', query: next ? { next } : {} }
}
