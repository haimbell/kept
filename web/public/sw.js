/*
 * Kept's service worker: Web Push only. It shows what the server pushed and opens the right page on a click. It
 * deliberately has no fetch handler and caches nothing: plans and tasks always come fresh from the server.
 * Served from the root (no-cache, see Program.cs) so its scope is the whole app.
 */
self.addEventListener('install', () => self.skipWaiting())
self.addEventListener('activate', (event) => event.waitUntil(self.clients.claim()))

// The payload is JSON from NotificationService: { title, body, url, tag, type }. Text in it is data, shown as text.
self.addEventListener('push', (event) => {
  let data = {}
  try {
    data = event.data ? event.data.json() : {}
  } catch {
    data = { body: event.data ? event.data.text() : '' }
  }
  const title = data.title || 'Kept'
  event.waitUntil(
    self.registration.showNotification(title, {
      body: data.body || '',
      tag: data.tag || undefined,
      // Act now stays on screen until the person deals with it.
      requireInteraction: data.type === 'ActNow',
      renotify: Boolean(data.tag),
      icon: '/icons/icon-192.png',
      badge: '/icons/badge-96.png',
      data: { url: sameOrigin(data.url) },
    }),
  )
})

// A click focuses an open Kept window and sends it there (the app routes it), or opens a new one.
self.addEventListener('notificationclick', (event) => {
  event.notification.close()
  const url = sameOrigin(event.notification.data && event.notification.data.url)
  event.waitUntil(
    (async () => {
      const windows = await self.clients.matchAll({ type: 'window', includeUncontrolled: true })
      const open = windows.find((w) => new URL(w.url).origin === self.location.origin)
      if (open) {
        await open.focus()
        open.postMessage({ type: 'kept:navigate', url })
        return
      }
      await self.clients.openWindow(url)
    })(),
  )
})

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

/** Only paths inside Kept are opened; anything else falls back to Today. */
function sameOrigin(url) {
  if (typeof url !== 'string' || !url.startsWith('/') || url.startsWith('//')) return '/today'
  return url
}
