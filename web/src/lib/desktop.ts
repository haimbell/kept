/**
 * The Kept desktop app (desktop/ in the repo) opens this web app in its own window. Web Push doesn't work there
 * (WKWebView, WebView2), so the app pairs itself as one of the person's devices and shows Kept's notifications natively.
 * It announces itself on `window.keptDesktop` before the page loads; `ready` settles with the endpoint of its device
 * once paired, the same endpoint the device list shows. Treat this window as reachable when that endpoint is in the
 * person's devices, exactly as a browser is when its push subscription's endpoint is.
 */
export interface KeptDesktop {
  version: string
  platform: 'macos' | 'windows' | 'linux' | string
  /** The paired device's endpoint, or null when not (yet) paired, e.g. before signing in. */
  ready: Promise<{ endpoint: string | null }>
}

/** The desktop app hosting this page, or null in a browser. */
export function keptDesktop(): KeptDesktop | null {
  const d = (globalThis as { keptDesktop?: KeptDesktop }).keptDesktop
  return d && typeof d === 'object' && d.ready instanceof Promise ? d : null
}

/** This window's device endpoint in the desktop app (null when not paired, or in a browser). */
export async function desktopEndpoint(): Promise<string | null> {
  const d = keptDesktop()
  if (!d) return null
  try {
    return (await d.ready).endpoint ?? null
  } catch {
    return null
  }
}

/**
 * Asks the desktop app to pair now (it otherwise retries every 15 seconds after signing in) and returns this window's
 * device endpoint, or null when it couldn't yet.
 */
export async function pairDesktop(): Promise<string | null> {
  const pair = (globalThis as { __keptDesktopPair?: () => Promise<unknown> }).__keptDesktopPair
  if (typeof pair === 'function') {
    try {
      await pair()
    } catch {
      // The app retries by itself.
    }
  }
  return desktopEndpoint()
}

/** A computer the desktop app runs on; null for phones, tablets (an iPad says "Macintosh" but has touch) and Linux. */
export type DesktopSystem = 'mac' | 'windows'
export function desktopSystem(userAgent: string, touch = false): DesktopSystem | null {
  if (/Windows NT/.test(userAgent)) return 'windows'
  if (/Macintosh/.test(userAgent) && !touch) return 'mac'
  return null
}

/** The installer to offer this browser: null inside the app, on other systems, or when the server hides it. */
export interface DesktopOffer {
  system: DesktopSystem
  url: string
}

let downloads: Promise<{ mac: string | null; windows: string | null } | null> | null = null

/** Asked once per page load (GET /api/desktop/downloads, anonymous); a failure just hides the offer. */
export async function desktopOffer(): Promise<DesktopOffer | null> {
  if (keptDesktop()) return null
  const system = desktopSystem(navigator.userAgent, navigator.maxTouchPoints > 1)
  if (!system) return null
  downloads ??= fetch('/api/desktop/downloads', { credentials: 'same-origin' })
    .then((r) => (r.ok ? r.json() : null))
    .catch(() => null)
  const url = (await downloads)?.[system] ?? null
  return url ? { system, url } : null
}
