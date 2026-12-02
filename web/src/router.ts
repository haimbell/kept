import { createRouter, createWebHistory } from 'vue-router'
import { isAdmin, isManager } from './api/auth'
import { currentUser, requiredStop } from './session'
import { isServerPath, safeNext } from './lib/next'
import { passwordRedirect } from './lib/password'
import { resumeStep, setupRedirect, setupUnfinished } from './lib/setupWizard'
import { routes } from './routes'

export { routes }

export const router = createRouter({ history: createWebHistory(), routes })

// Whether this page load already sent the person into the unfinished wizard; after "Later", Today stays Today.
let sentToSetup = false

router.beforeEach(async (to) => {
  // An invite link works signed out; signed in as someone, it still shows (they may be on a shared computer).
  if (to.meta.public) return
  const stop = await requiredStop()
  // Signed out: sign in, then come back here.
  if (stop && to.name !== stop) return stop === 'login' && to.name !== 'today' ? { name: stop, query: { next: to.fullPath } } : { name: stop }
  // Signed in with a one-time password: their own password first, then on to where they were going.
  const password = stop ? null : passwordRedirect(currentUser.value, to)
  if (password) return password
  if (!stop && to.name === 'login') {
    const next = safeNext(to.query.next)
    if (next && isServerPath(next)) {
      window.location.assign(next)
      return false
    }
    return next ?? { name: 'today' }
  }
  if (!stop && to.name === 'setup') {
    return setupUnfinished(currentUser.value) ? { name: 'setup-step', params: { step: resumeStep(currentUser.value) } } : { name: 'today' }
  }
  if (!stop) {
    const wizard = setupRedirect(currentUser.value, to, sentToSetup)
    if (wizard || to.name === 'setup-step') sentToSetup = true
    if (wizard) return wizard
  }
  const role = to.meta.role
  if (role === 'manager' && !isManager(currentUser.value)) return { name: 'today' }
  if (role === 'admin' && !isAdmin(currentUser.value)) return { name: 'today' }
})
