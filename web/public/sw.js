/*
 * Kept's service worker: Web Push only. It shows what the server pushed, opens the right page on a click and posts a
 * check-in's answer (or a waiting task's or routine's Accept) from its buttons. It deliberately has no fetch handler and caches nothing: plans and tasks always
 * come fresh from the server.
 * Served from the root (no-cache, see Program.cs) so its scope is the whole app.
 */
self.addEventListener('install', () => self.skipWaiting())
self.addEventListener('activate', (event) => event.waitUntil(self.clients.claim()))

// The payload is JSON from NotificationService: { title, body, url, tag, type }, and for a check-in or a task or routine
// waiting for the person's reply also { token, actions: [{ action, title, open? }], answerPath? }. Text in it is data, shown as text.
self.addEventListener('push', (event) => {
  let data = {}
  try {
    data = event.data ? event.data.json() : {}
  } catch {
    data = { body: event.data ? event.data.text() : '' }
  }
  const title = data.title || 'Kept'
  const actions = checkInActions(data)
  // Browsers show two or three buttons (Notification.maxActions); iOS shows none, and a tap opens Kept to answer there.
  const max = self.Notification && typeof self.Notification.maxActions === 'number' ? self.Notification.maxActions : actions.length
  event.waitUntil(
    self.registration.showNotification(title, {
      body: data.body || '',
      tag: data.tag || undefined,
      // Act now stays on screen until the person deals with it; so does a check-in, until it is answered.
      requireInteraction: data.type === 'ActNow' || data.type === 'CheckIn',
      renotify: Boolean(data.tag),
      icon: '/icons/icon-192.png',
      badge: '/icons/badge-96.png',
      actions: actions.slice(0, max).map((a) => ({ action: a.action, title: a.title })),
      data: { url: sameOrigin(data.url), token: typeof data.token === 'string' ? data.token : null, actions, answerPath: answerPath(data.answerPath) },
    }),
  )
})

// A click focuses an open Kept window and sends it there (the app routes it), or opens a new one. A check-in's answer
// button posts the answer with its single-use token instead, then shows what happened ("✓ Started 09:32"); if that
// fails (offline, expired), Kept opens on the task so the person can answer there.
self.addEventListener('notificationclick', (event) => {
  event.notification.close()
  const data = event.notification.data || {}
  const chosen = event.action ? (Array.isArray(data.actions) ? data.actions : []).find((a) => a.action === event.action) : null
  if (chosen && !chosen.open && data.token) {
    event.waitUntil(
      (async () => {
        const answered = await answer(data.token, chosen.action, answerPath(data.answerPath))
        if (answered) {
          await self.registration.showNotification(answered.text || 'Kept', {
            tag: event.notification.tag || 'kept-checkin',
            silent: true,
            icon: '/icons/icon-192.png',
            badge: '/icons/badge-96.png',
            data: { url: sameOrigin(answered.url || data.url) },
          })
          return
        }
        await openKept(sameOrigin(data.url))
      })(),
    )
    return
  }
  event.waitUntil(openKept(sameOrigin(chosen && chosen.open ? chosen.open : data.url)))
})

/** Posts the chosen answer; the server's reply ({ text, url }) when it took it, else null. */
async function answer(token, action, path) {
  try {
    const response = await fetch(path, {
      method: 'POST',
      credentials: 'same-origin',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ token, action }),
    })
    if (!response.ok) return null
    return await response.json().catch(() => ({}))
  } catch {
    return null
  }
}

async function openKept(url) {
  const windows = await self.clients.matchAll({ type: 'window', includeUncontrolled: true })
  const open = windows.find((w) => new URL(w.url).origin === self.location.origin)
  if (open) {
    await open.focus()
    open.postMessage({ type: 'kept:navigate', url })
    return
  }
  await self.clients.openWindow(url)
}

/** A check-in's buttons as sent: only well-formed ones, with Kept's own paths to open. */
function checkInActions(data) {
  if (!Array.isArray(data.actions)) return []
  return data.actions
    .filter((a) => a && typeof a.action === 'string' && typeof a.title === 'string')
    .map((a) => (typeof a.open === 'string' ? { action: a.action, title: a.title, open: sameOrigin(a.open) } : { action: a.action, title: a.title }))
}

// The browser rotated the subscription: register the new one so pushes keep arriving.
self.addEventListener('pushsubscriptionchange', (event) => {
  event.waitUntil(
    (async () => {
      const old = event.oldSubscription
      const key = old && old.options ? old.options.applicationServerKey : null
      const sub = event.newSubscription || (key ? await self.registration.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: key }) : null)
      if (!sub) return
      const json = sub.toJSON()
      await fetch('/api/notifications/devices', {
        method: 'POST',
        credentials: 'same-origin',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ endpoint: json.endpoint, p256dh: json.keys.p256dh, auth: json.keys.auth, label: 'Browser' }),
      })
    })(),
  )
})

/** Where an answer is posted: one of Kept's own answer endpoints, the check-ins one unless the push names another. */
function answerPath(path) {
  return path === '/api/acceptance/answer' || path === '/api/routines/answer' ? path : '/api/check-ins/answer'
}

/** Only paths inside Kept are opened; anything else falls back to Today. */
function sameOrigin(url) {
  if (typeof url !== 'string' || !url.startsWith('/') || url.startsWith('//')) return '/today'
  return url
}
