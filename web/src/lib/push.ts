/**
 * Web Push in the browser: whether this device can get pushes, and why not; the device's label; turning the VAPID
 * key into what PushManager wants. The service worker itself is public/sw.js.
 */

/** Why push can't work here, or null when it can: no HTTPS, iOS outside the Home Screen app, or no support at all. */
export type PushBlock = 'insecure' | 'iosNotInstalled' | 'iosTooOld' | 'unsupported' | null

export interface PushEnvironment {
  secure: boolean
  userAgent: string
  /** navigator.standalone (iOS) or display-mode: standalone. */
  standalone: boolean
  hasServiceWorker: boolean
  hasPushManager: boolean
  hasNotification: boolean
}

/** iOS and iPadOS version from a Safari/WebKit user agent ("OS 16_4"), or null elsewhere. iPadOS 13+ says "Macintosh" with touch. */
export function iosVersion(userAgent: string, touch = false): number | null {
  const m = /(?:iPhone|iPad|iPod).*? OS (\d+)_(\d+)/.exec(userAgent)
  if (m) return Number(m[1]) + Number(m[2]) / 100
  if (touch && /Macintosh/.test(userAgent) && /Version\/(\d+)\.(\d+)/.test(userAgent)) {
    const v = /Version\/(\d+)\.(\d+)/.exec(userAgent)!
    return Number(v[1]) + Number(v[2]) / 100
  }
  return null
}

/**
 * Push needs a secure context (HTTPS, or localhost), and on iPhone and iPad it works only in Kept added to the Home
 * Screen, from iOS 16.4.
 */
export function pushBlock(env: PushEnvironment, touch = false): PushBlock {
  if (!env.secure) return 'insecure'
  const ios = iosVersion(env.userAgent, touch)
  if (ios !== null) {
    if (ios < 16.04) return 'iosTooOld'
    if (!env.standalone) return 'iosNotInstalled'
  }
  if (!env.hasServiceWorker || !env.hasPushManager || !env.hasNotification) return 'unsupported'
  return null
}

/** This browser, as the device list names it: "Chrome on macOS", "Safari on iPhone". */
export function deviceLabel(userAgent: string): string {
  const os = /iPhone/.test(userAgent) ? 'iPhone'
    : /iPad/.test(userAgent) ? 'iPad'
    : /Android/.test(userAgent) ? 'Android'
    : /Windows/.test(userAgent) ? 'Windows'
    : /Mac OS X|Macintosh/.test(userAgent) ? 'macOS'
    : /CrOS/.test(userAgent) ? 'ChromeOS'
    : /Linux/.test(userAgent) ? 'Linux'
    : null
  const browser = /Edg\//.test(userAgent) ? 'Edge'
    : /OPR\//.test(userAgent) ? 'Opera'
    : /SamsungBrowser/.test(userAgent) ? 'Samsung Internet'
    : /Firefox\/|FxiOS/.test(userAgent) ? 'Firefox'
    : /Chrome\/|CriOS/.test(userAgent) ? 'Chrome'
    : /Safari\//.test(userAgent) ? 'Safari'
    : 'Browser'
  return os ? `${browser} on ${os}` : browser
}

/** The VAPID public key (base64url) as the bytes PushManager.subscribe wants. */
export function keyBytes(base64url: string): Uint8Array<ArrayBuffer> {
  const base64 = base64url.replace(/-/g, '+').replace(/_/g, '/') + '='.repeat((4 - (base64url.length % 4)) % 4)
  const raw = atob(base64)
  const bytes = new Uint8Array(new ArrayBuffer(raw.length))
  for (let i = 0; i < raw.length; i++) bytes[i] = raw.charCodeAt(i)
  return bytes
}

/** This browser's environment, read once. */
export function currentEnvironment(): PushEnvironment {
  const nav = navigator as Navigator & { standalone?: boolean }
  return {
    secure: window.isSecureContext,
    userAgent: navigator.userAgent,
    standalone: nav.standalone === true || window.matchMedia?.('(display-mode: standalone)').matches === true,
    hasServiceWorker: 'serviceWorker' in navigator,
    hasPushManager: 'PushManager' in window,
    hasNotification: 'Notification' in window,
  }
}

/** Registers public/sw.js (push only, no caching). Safe to call more than once. */
export async function registerServiceWorker(): Promise<ServiceWorkerRegistration | null> {
  if (!('serviceWorker' in navigator) || !window.isSecureContext) return null
  try {
    return await navigator.serviceWorker.register('/sw.js', { scope: '/' })
  } catch {
    return null
  }
}

/** Only paths inside the app are followed from a notification click. */
export function appPath(url: unknown): string | null {
  return typeof url === 'string' && url.startsWith('/') && !url.startsWith('//') ? url : null
}

/**
 * What Slack DMs still need for this person, or null when they work with buttons: no Kept bot yet (an admin adds it),
 * their own Slack not connected, or Kept not on a public https address (DMs then link to Kept instead of buttons).
 */
export type SlackNote = 'noBot' | 'notConnected' | 'notReachable' | null

export function slackNote(s: { bot: boolean; connected: boolean; interactive: boolean }): SlackNote {
  if (!s.bot) return 'noBot'
  if (!s.connected) return 'notConnected'
  return s.interactive ? null : 'notReachable'
}

/** Whether a subscription was made with this VAPID key; one made with another (a reinstalled server) can't be pushed to. */
export function sameKey(a: ArrayBuffer | null, b: Uint8Array): boolean {
  if (!a) return false
  const x = new Uint8Array(a)
  return x.length === b.length && x.every((v, i) => v === b[i])
}

/**
 * Why Kept is held behind the "turn on notifications" page, or 'checking' while that isn't known yet, or null when this
 * browser has a working subscription the server knows. Push is required to use Kept: off (never turned on, or this
 * browser's subscription is gone), denied (the browser won't ask again) or a PushBlock (it can't here).
 */
/** A device whose last this-many pushes failed doesn't count as working (TeamLoadService.FailingAfter on the server). */
export const FAILING_AFTER = 3

/** desktopPairing: in the Kept desktop app, which is still registering itself as this person's device (see lib/desktop.ts). */
export type PushGate = Exclude<PushBlock, null> | 'denied' | 'off' | 'desktopPairing' | 'checking' | null

export interface PushGateInput {
  block: PushBlock
  permission: NotificationPermission | 'unsupported'
  /** This browser has a subscription made with the install's key; null until looked up. */
  subscribed: boolean | null
  /** The server has that subscription among the person's devices, and pushes to it aren't failing; null until looked up. */
  registered: boolean | null
}

export function pushGate(i: PushGateInput): PushGate {
  if (i.block) return i.block
  if (i.permission === 'unsupported') return 'unsupported'
  if (i.permission === 'denied') return 'denied'
  if (i.permission === 'default') return 'off'
  if (i.subscribed === null) return 'checking'
  if (!i.subscribed) return 'off'
  if (i.registered === null) return 'checking'
  return i.registered ? null : 'off'
}

/** Whose site settings to explain when notifications were blocked: the iPhone app's are in the Settings app. */
export type SiteSettings = 'chrome' | 'edge' | 'firefox' | 'safari' | 'iosApp' | 'other'

export function siteSettings(userAgent: string, touch = false): SiteSettings {
  if (iosVersion(userAgent, touch) !== null) return 'iosApp'
  if (/Edg\//.test(userAgent)) return 'edge'
  if (/Firefox\//.test(userAgent)) return 'firefox'
  if (/OPR\/|SamsungBrowser/.test(userAgent)) return 'other'
  if (/Chrome\//.test(userAgent)) return 'chrome'
  if (/Safari\//.test(userAgent)) return 'safari'
  return 'other'
}
