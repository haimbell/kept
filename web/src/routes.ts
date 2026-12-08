import type { LocationQuery, RouteRecordRaw } from 'vue-router'

declare module 'vue-router' {
  interface RouteMeta {
    /** Setup and login: no app shell. */
    bare?: boolean
    /** Open signed out too (an invite link): the router doesn't send it to sign-in. */
    public?: boolean
    /** Who may open it; others go to Today. */
    role?: 'manager' | 'admin'
    /** Which settings group it belongs to: My settings or Admin (the tab row SettingsLayout shows). */
    group?: 'mine' | 'admin'
  }
}

/** Today in week mode, keeping the rest of the query (the old /week?start=… becomes /today?view=week&start=…). */
export const weekRedirect = (to: { query: LocationQuery }) => ({ name: 'today', query: { ...to.query, view: 'week' } })
/** The old /today?view=all (All work as a Today mode) as its own page, keeping the saved filter and the open task. */
export const allWorkRedirect = (to: { query: LocationQuery }) => {
  if (to.query.view !== 'all') return true
  const { view: _, ...rest } = to.query
  return { name: 'work', query: rest }
}
/** Today with the "need you" drawer open on everything (the old Needs attention page). */
export const attentionRedirect = (to: { query: LocationQuery }) => ({ name: 'today', query: { ...to.query, attention: 'all' } })

/**
 * Every screen in the designs has its route and its own view file here. The top bar has Today, All work and (managers) Team. Slices replace the view file;
 * they shouldn't need to edit this list. Settings children render inside SettingsLayout's tab row, in two groups:
 * My settings and Admin. Today is the only main page: Week is its week mode and Needs attention its strip, so the
 * old paths redirect there and links people saved keep working.
 */
export const routes: RouteRecordRaw[] = [
  { path: '/', redirect: { name: 'today' } },
  // All work was Today's third mode (?view=all) before it got its own page: those links open it, filter and task kept.
  { path: '/today', name: 'today', component: () => import('./views/TodayView.vue'), beforeEnter: allWorkRedirect },
  { path: '/work', name: 'work', component: () => import('./views/WorkView.vue') },
  { path: '/today/actual', name: 'today-actual', component: () => import('./views/TodayActualView.vue') },
  { path: '/week', name: 'week', redirect: weekRedirect },
  { path: '/attention', name: 'attention', redirect: attentionRedirect },
  { path: '/search', name: 'search', component: () => import('./views/SearchView.vue') },
  { path: '/team', name: 'team', component: () => import('./views/TeamView.vue'), meta: { role: 'manager' } },
  { path: '/team/:userId', name: 'person', component: () => import('./views/PersonView.vue'), props: true, meta: { role: 'manager' } },
  {
    path: '/settings',
    name: 'settings',
    component: () => import('./views/settings/SettingsLayout.vue'),
    redirect: { name: 'settings-hours' },
    children: [
      // My settings. Connections stays at /settings/connections: OAuth callbacks come back there.
      { path: 'hours', name: 'settings-hours', component: () => import('./views/settings/HoursView.vue'), meta: { group: 'mine' } },
      { path: 'constants', name: 'settings-constants', component: () => import('./views/settings/ConstantsView.vue'), meta: { group: 'mine' } },
      { path: 'connections', name: 'settings-connections', component: () => import('./views/settings/ConnectionsView.vue'), props: { scope: 'mine' }, meta: { group: 'mine' } },
      { path: 'connections/consent', name: 'settings-consent', component: () => import('./views/settings/ConsentView.vue'), meta: { group: 'mine' } },
      { path: 'chatbot', name: 'settings-chatbot', component: () => import('./views/settings/ChatbotView.vue'), meta: { group: 'mine' } },
      { path: 'notifications', name: 'settings-notifications', component: () => import('./views/settings/NotificationsView.vue'), meta: { group: 'mine' } },
      { path: 'language', name: 'settings-language', component: () => import('./views/settings/LanguageView.vue'), meta: { group: 'mine' } },
      // Admin.
      { path: 'people', name: 'settings-people', component: () => import('./views/settings/PeopleView.vue'), meta: { role: 'admin', group: 'admin' } },
      { path: 'policies', name: 'settings-policies', component: () => import('./views/settings/PoliciesView.vue'), meta: { role: 'admin', group: 'admin' } },
      { path: 'clients', name: 'settings-clients', component: () => import('./views/settings/ClientsView.vue'), meta: { role: 'admin', group: 'admin' } },
      { path: 'connector-apps/:id/feed', name: 'settings-connection-feed', component: () => import('./views/settings/ConnectionFeedView.vue'), meta: { role: 'admin', group: 'admin' } },
      { path: 'connector-apps', name: 'settings-connector-apps', component: () => import('./views/settings/ConnectionsView.vue'), props: { scope: 'org' }, meta: { role: 'admin', group: 'admin' } },
      { path: 'ai-spend', name: 'settings-ai-spend', component: () => import('./views/settings/AiSpendView.vue'), meta: { role: 'admin', group: 'admin' } },
      { path: 'targets', name: 'settings-targets', component: () => import('./views/settings/TargetsView.vue'), meta: { role: 'admin', group: 'admin' } },
      { path: 'week', name: 'settings-week', component: () => import('./views/settings/CompanyWeekView.vue'), meta: { role: 'admin', group: 'admin' } },
      { path: 'holidays', name: 'settings-holidays', component: () => import('./views/settings/HolidaysView.vue'), meta: { role: 'admin', group: 'admin' } },
      { path: 'reminders', name: 'settings-reminders', component: () => import('./views/settings/RemindersView.vue'), meta: { role: 'admin', group: 'admin' } },
    ],
  },
  { path: '/setup', name: 'setup', component: () => import('./views/SetupView.vue'), meta: { bare: true } },
  // The wizard after the account: week, connect, ai (admins), chatbot, start. Reachable after finishing too.
  { path: '/setup/:step', name: 'setup-step', component: () => import('./views/SetupWizardView.vue'), props: true, meta: { bare: true } },
  // An invite link: choose a password (or use SSO) and go into setup.
  { path: '/welcome', name: 'welcome', component: () => import('./views/WelcomeView.vue'), meta: { bare: true, public: true } },
  { path: '/login', name: 'login', component: () => import('./views/LoginView.vue'), meta: { bare: true } },
  // Set a new password: first, after signing in with a one-time one, or any time from the profile menu.
  { path: '/password', name: 'password', component: () => import('./views/PasswordView.vue'), meta: { bare: true } },
  { path: '/:rest(.*)*', redirect: { name: 'today' } },
]
