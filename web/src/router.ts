import { createRouter, createWebHistory } from 'vue-router'
import { requiredStop } from './session'

export const router = createRouter({
  history: createWebHistory(),
  routes: [
    { path: '/', name: 'today', component: () => import('./views/TodayView.vue') },
    { path: '/setup', name: 'setup', component: () => import('./views/SetupView.vue'), meta: { bare: true } },
    { path: '/login', name: 'login', component: () => import('./views/LoginView.vue'), meta: { bare: true } },
    { path: '/:rest(.*)*', redirect: '/' },
  ],
})

router.beforeEach(async (to) => {
  const stop = await requiredStop()
  if (stop && to.name !== stop) return { name: stop }
  if (!stop && (to.name === 'setup' || to.name === 'login')) return { name: 'today' }
})
