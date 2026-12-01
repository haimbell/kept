import { ref } from 'vue'
import { notificationsApi, type NotificationsInfo } from '../api/notifications'
import { currentEnvironment, deviceLabel, FAILING_AFTER, keyBytes, pushBlock, pushGate, registerServiceWorker, sameKey, type PushGate } from '../lib/push'
import { desktopEndpoint, keptDesktop, pairDesktop } from '../lib/desktop'

/**
 * Push is required to use Kept: App holds every page except sign-in, password and setup behind PushBlocker until
 * this browser has a working subscription the server knows. One state for the whole app. It is checked when someone
 * signs in, when the tab comes back into view (after changing site settings, or adding Kept to the Home Screen) and
 * when the browser's permission changes. When the server can't be asked, people are let in rather than locked out.
 */
export const pushState = ref<PushGate>('checking')
/** The browser was asked and didn't say Allow (closed the prompt), it is still blocked, or turning on failed: the blocker says so. */
export const pushProblem = ref<'notAllowed' | 'stillBlocked' | 'failed' | null>(null)
export const pushBusy = ref(false)

let run = 0

const permissionNow = (): NotificationPermission | 'unsupported' => ('Notification' in window ? Notification.permission : 'unsupported')

/** The server has this subscription and its recent pushes aren't all failing. */
const working = (info: NotificationsInfo, endpoint: string) => info.devices.some((d) => d.endpoint === endpoint && d.failures < FAILING_AFTER)

/** Looks at this browser and the person's devices, and sets pushState. */
export async function checkPush(): Promise<PushGate> {
  const mine = ++run
  const set = (state: PushGate) => {
    if (mine === run) pushState.value = state
    return pushState.value
  }
  // npm run dev:mock has no push service behind it: let people in, or show the blocker in the state ?mockGate= names
  // (removed from production builds).
  if (import.meta.env.MODE === 'mock') return set((new URLSearchParams(window.location.search).get('mockGate') as PushGate) || null)
  if (keptDesktop()) return set(await checkDesktop())
  const block = pushBlock(currentEnvironment(), navigator.maxTouchPoints > 1)
  const permission = block ? 'unsupported' : permissionNow()
  const early = pushGate({ block, permission, subscribed: null, registered: null })
  if (early !== 'checking') return set(early)
  try {
    const registration = await navigator.serviceWorker.getRegistration('/')
    const sub = await registration?.pushManager.getSubscription()
    if (!sub) return set('off')
    let info: NotificationsInfo
    try {
      info = await notificationsApi.get()
    } catch {
      // Can't tell (offline, the server restarting): don't hold anyone out of Kept over that.
      return set(null)
    }
    const subscribed = sameKey(sub.options.applicationServerKey, keyBytes(info.publicKey))
    return set(pushGate({ block, permission, subscribed, registered: working(info, sub.endpoint) }))
  } catch {
    return set('off')
  }
}

/**
 * In the Kept desktop app the app is the device: it pairs itself once someone is signed in and shows Kept's
 * notifications natively, so the browser's permission and subscription don't apply. The same rule as a browser: let
 * in when its device is among the person's devices and not failing (the server marks it failing when the app stopped
 * collecting), otherwise wait while it pairs (again).
 */
async function checkDesktop(again = false): Promise<PushGate> {
  const endpoint = again ? await pairDesktop() : await desktopEndpoint()
  if (!endpoint) return 'desktopPairing'
  let info: NotificationsInfo
  try {
    info = await notificationsApi.get()
  } catch {
    return null
  }
  return working(info, endpoint) ? null : 'desktopPairing'
}

/** While the desktop app is pairing: asks it to pair now, then checks again. */
export async function checkDesktopAgain(): Promise<PushGate> {
  const mine = ++run
  const state = await checkDesktop(true)
  if (mine === run) pushState.value = state
  return pushState.value
}

/**
 * Subscribes this browser with the install's key and registers it with the server. A subscription the server doesn't
 * have (removed, or gone at the push service), whose pushes keep failing or made with another key is replaced with a
 * fresh one, and a failing one is taken off the device list. Needs permission.
 */
export async function subscribeThisBrowser(info: NotificationsInfo): Promise<void> {
  const registration = (await registerServiceWorker()) && (await navigator.serviceWorker.ready)
  if (!registration) throw new Error('no service worker')
  const key = keyBytes(info.publicKey)
  let sub = await registration.pushManager.getSubscription()
  if (sub && (!sameKey(sub.options.applicationServerKey, key) || !working(info, sub.endpoint))) {
    const old = info.devices.find((d) => d.endpoint === sub!.endpoint)
    if (old) await notificationsApi.removeDevice(old.id)
    await sub.unsubscribe()
    sub = null
  }
  sub ??= await registration.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: key })
  const json = sub.toJSON()
  await notificationsApi.addDevice({ endpoint: sub.endpoint, p256dh: json.keys?.p256dh ?? '', auth: json.keys?.auth ?? '', label: deviceLabel(navigator.userAgent) })
}

/** The blocker's button: asks permission (first, while it is still the click), then subscribes and registers. */
export async function turnOnPush(): Promise<void> {
  if (pushBusy.value) return
  pushBusy.value = true
  pushProblem.value = null
  try {
    const permission = 'Notification' in window ? await Notification.requestPermission() : 'denied'
    if (permission !== 'granted') {
      if (permission === 'default') pushProblem.value = 'notAllowed'
      await checkPush()
      return
    }
    await subscribeThisBrowser(await notificationsApi.get())
    if ((await checkPush()) !== null) pushProblem.value = 'failed'
  } catch {
    pushProblem.value = 'failed'
  } finally {
    pushBusy.value = false
  }
}

let watching = false

/** Checks again when the tab is back in view or the permission changes. Once per page load. */
export function watchPush() {
  if (watching) return
  watching = true
  document.addEventListener('visibilitychange', () => {
    if (document.visibilityState === 'visible') void checkPush()
  })
  void navigator.permissions?.query({ name: 'notifications' }).then((status) => {
    status.addEventListener('change', () => void checkPush())
  }).catch(() => undefined)
}
