import { createRouter, createWebHistory, type RouteRecordRaw } from 'vue-router'
import { isAdmin, isManager } from './api/auth'
import { currentUser, requiredStop } from './session'
import { isServerPath, safeNext } from './lib/next'

declare module 'vue-router' {
  interface RouteMeta {
    /** Setup and login: no app shell. */
    bare?: boolean
    /** Who may open it; others go to Today. */
    role?: 'manager' | 'admin'
  }
}

/**
 * Every screen in the designs has its route and its own view file here. Slices replace the view file;
 * they shouldn't need to edit this list. Settings children render inside SettingsLayout's sub-nav.
 */
export const routes: RouteRecordRaw[] = [
  { path: '/', redirect: { name: 'today' } },
  { path: '/today', name: 'today', component: () => import('./views/TodayView.vue') },
  { path: '/today/actual', name: 'today-actual', component: () => import('./views/TodayActualView.vue') },
  { path: '/week', name: 'week', component: () => import('./views/WeekView.vue') },
  { path: '/attention', name: 'attention', component: () => import('./views/AttentionView.vue') },
  { path: '/search', name: 'search', component: () => import('./views/SearchView.vue') },
  { path: '/team', name: 'team', component: () => import('./views/TeamView.vue'), meta: { role: 'manager' } },
  { path: '/team/:userId', name: 'person', component: () => import('./views/PersonView.vue'), props: true, meta: { role: 'manager' } },
  {
    path: '/settings',
    name: 'settings',
    component: () => import('./views/settings/SettingsLayout.vue'),
    redirect: () => ({ name: isAdmin(currentUser.value) ? 'settings-policies' : 'settings-constants' }),
    children: [
      { path: 'policies', name: 'settings-policies', component: () => import('./views/settings/PoliciesView.vue'), meta: { role: 'admin' } },
      { path: 'clients', name: 'settings-clients', component: () => import('./views/settings/ClientsView.vue'), meta: { role: 'admin' } },
      { path: 'connections', name: 'settings-connections', component: () => import('./views/settings/ConnectionsView.vue') },
      { path: 'connections/consent', name: 'settings-consent', component: () => import('./views/settings/ConsentView.vue') },
      { path: 'chatbot', name: 'settings-chatbot', component: () => import('./views/settings/ChatbotView.vue') },
      { path: 'constants', name: 'settings-constants', component: () => import('./views/settings/ConstantsView.vue') },
      { path: 'targets', name: 'settings-targets', component: () => import('./views/settings/TargetsView.vue'), meta: { role: 'admin' } },
      { path: 'ai-spend', name: 'settings-ai-spend', component: () => import('./views/settings/AiSpendView.vue'), meta: { role: 'admin' } },
    ],
  },
  { path: '/setup', name: 'setup', component: () => import('./views/SetupView.vue'), meta: { bare: true } },
  { path: '/login', name: 'login', component: () => import('./views/LoginView.vue'), meta: { bare: true } },
  { path: '/:rest(.*)*', redirect: { name: 'today' } },
]

export const router = createRouter({ history: createWebHistory(), routes })

router.beforeEach(async (to) => {
  const stop = await requiredStop()
  // Signed out: sign in, then come back here.
  if (stop && to.name !== stop) return stop === 'login' && to.name !== 'today' ? { name: stop, query: { next: to.fullPath } } : { name: stop }
  if (!stop && to.name === 'login') {
    const next = safeNext(to.query.next)
    if (next && isServerPath(next)) {
      window.location.assign(next)
      return false
    }
    return next ?? { name: 'today' }
  }
  if (!stop && to.name === 'setup') return { name: 'today' }
  const role = to.meta.role
  if (role === 'manager' && !isManager(currentUser.value)) return { name: 'today' }
  if (role === 'admin' && !isAdmin(currentUser.value)) return { name: 'today' }
})
