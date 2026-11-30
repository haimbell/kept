import { afterEach, describe, expect, it, vi } from 'vitest'
import { h, nextTick } from 'vue'
import { authApi, type CurrentUser } from '../api/auth'
import { notificationsApi, type NotificationsInfo, type PushDevice } from '../api/notifications'
import { checkDesktopAgain, checkPush, pushProblem, pushState } from '../composables/usePushGate'
import { currentUser } from '../session'
import { mount, textOf } from '../test/mount'
import PushBlocker from './PushBlocker.vue'

const flush = () => new Promise((r) => setTimeout(r, 0))
const chromeMac = 'Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/141.0.0.0 Safari/537.36'
const firefox = 'Mozilla/5.0 (X11; Linux x86_64; rv:140.0) Gecko/20100101 Firefox/140.0'
const iphone = 'Mozilla/5.0 (iPhone; CPU iPhone OS 17_5 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.5 Mobile/15E148 Safari/604.1'
// The install's key ("BAEC_w" is [4, 1, 2, 255]); a subscription made with it, at this endpoint.
const publicKey = 'BAEC_w'
const endpoint = 'https://fcm.googleapis.com/fcm/send/this-browser'

afterEach(() => {
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
  currentUser.value = null
  pushState.value = 'checking'
  pushProblem.value = null
})

const user: CurrentUser = {
  id: 'u', displayName: 'Noa Peretz', email: 'noa@halden.example', language: 'en', timeZone: 'Asia/Jerusalem', roles: ['member'],
  org: { id: 'o', name: 'Halden', mode: 'organisation' }, jobRole: null, teams: [],
  setup: { step: null, template: null, completedAt: null }, mustChangePassword: false,
}
const device = (over: Partial<PushDevice> = {}): PushDevice => ({
  id: 'd1', label: 'Chrome on macOS', endpoint, createdAt: '2026-11-30T08:00:00Z', lastSuccessAt: null, lastFailureAt: null, failures: 0, ...over,
})
const info = (devices: PushDevice[]): NotificationsInfo => ({
  publicKey, devices, settings: { actNow: true, needsYou: true, morning: true, checkIns: true, channel: 'push' },
  slack: { bot: false, connected: false, interactive: false, publicUrl: null },
  reminders: { key: 'firm', name: null, intervalMinutes: 60, atBlockEnd: true, bySlack: false },
})

/** A browser: its user agent, permission, and the subscription its service worker has (or gets on subscribe). */
function browser(opts: { userAgent?: string; permission?: NotificationPermission; subscribed?: boolean; askAnswer?: NotificationPermission; standalone?: boolean } = {}) {
  let permission = opts.permission ?? 'default'
  const sub = {
    endpoint,
    options: { applicationServerKey: new Uint8Array([4, 1, 2, 255]).buffer },
    toJSON: () => ({ endpoint, keys: { p256dh: 'p', auth: 'a' } }),
    unsubscribe: vi.fn(async () => true),
  }
  let current = opts.subscribed ? sub : null
  const pushManager = { getSubscription: async () => current, subscribe: vi.fn(async () => (current = sub)) }
  const registration = { pushManager }
  const Notification = {
    get permission() {
      return permission
    },
    requestPermission: vi.fn(async () => (permission = opts.askAnswer ?? permission)),
  }
  vi.stubGlobal('navigator', {
    userAgent: opts.userAgent ?? chromeMac,
    maxTouchPoints: 0,
    standalone: opts.standalone,
    serviceWorker: { getRegistration: async () => registration, register: async () => registration, ready: Promise.resolve(registration) },
  })
  vi.stubGlobal('window', { isSecureContext: true, location: { host: 'kept.halden.example' }, matchMedia: () => ({ matches: false }), PushManager: class {}, Notification })
  vi.stubGlobal('Notification', Notification)
  return { Notification, pushManager, sub }
}

async function open() {
  currentUser.value = user
  // As App shows it: the blocker for whatever pushState says.
  return mount({ render: () => (pushState.value && pushState.value !== 'checking' ? h(PushBlocker, { state: pushState.value }) : null) }, {})
}
describe('checkPush', () => {
  it('lets Kept in when this browser is subscribed with the install key and the server has it', async () => {
    browser({ permission: 'granted', subscribed: true })
    vi.spyOn(notificationsApi, 'get').mockResolvedValue(info([device()]))
    expect(await checkPush()).toBeNull()
  })

  it('holds Kept when the browser was never asked, or blocked it', async () => {
    browser({ permission: 'default' })
    expect(await checkPush()).toBe('off')
    browser({ permission: 'denied' })
    expect(await checkPush()).toBe('denied')
  })

  it('holds Kept when the server lost this subscription, or every push to it lately failed', async () => {
    browser({ permission: 'granted', subscribed: true })
    const get = vi.spyOn(notificationsApi, 'get').mockResolvedValue(info([device({ endpoint: 'https://fcm.googleapis.com/fcm/send/another' })]))
    expect(await checkPush()).toBe('off')
    get.mockResolvedValue(info([device({ failures: 3 })]))
    expect(await checkPush()).toBe('off')
    get.mockResolvedValue(info([device({ failures: 2 })]))
    expect(await checkPush()).toBeNull()
  })

  it('lets people in when the server cannot be asked, rather than lock them out', async () => {
    browser({ permission: 'granted', subscribed: true })
    vi.spyOn(notificationsApi, 'get').mockRejectedValue(new Error('offline'))
    expect(await checkPush()).toBeNull()
  })

  it('on an iPhone in Safari, says to add Kept to the Home Screen first', async () => {
    browser({ userAgent: iphone })
    expect(await checkPush()).toBe('iosNotInstalled')
  })
})

describe('PushBlocker (clicks)', () => {
  it('asks for notifications, subscribes this browser, registers it and lets Kept in', async () => {
    const b = browser({ permission: 'default', askAnswer: 'granted' })
    vi.spyOn(notificationsApi, 'get').mockResolvedValueOnce(info([])).mockResolvedValue(info([device()]))
    const add = vi.spyOn(notificationsApi, 'addDevice').mockResolvedValue(device())
    await checkPush()
    const m = await open()
    const text = textOf(m.root)
    expect(text).toContain('Turn on notifications to use Kept')
    expect(text).toContain("They still wait for your working hours and stay quiet while you're on leave.")
    expect(text).toContain('Signed in as Noa Peretz')
    expect(m.find('button').map(textOf)).toEqual(['Turn on notifications', 'Sign out'])
    expect(m.find('a').map(textOf)).toContain('Change password')

    await m.click(m.find('button', 'pri')[0]!)
    await flush()
    await flush()
    expect(b.Notification.requestPermission).toHaveBeenCalledOnce()
    expect(b.pushManager.subscribe).toHaveBeenCalledOnce()
    expect(add).toHaveBeenCalledWith({ endpoint, p256dh: 'p', auth: 'a', label: 'Chrome on macOS' })
    expect(pushState.value).toBeNull()
  })

  it('says so when the prompt was closed without Allow, and stays', async () => {
    browser({ permission: 'default', askAnswer: 'default' })
    await checkPush()
    const m = await open()
    await m.click(m.find('button', 'pri')[0]!)
    await flush()
    await nextTick()
    expect(textOf(m.root)).toContain("Your browser didn't turn them on. Try again and choose Allow.")
    expect(pushState.value).toBe('off')
  })

  it('replaces a subscription whose pushes keep failing, and takes the old device off the list', async () => {
    const b = browser({ permission: 'granted', subscribed: true })
    vi.spyOn(notificationsApi, 'get').mockResolvedValueOnce(info([device({ failures: 4 })])).mockResolvedValueOnce(info([device({ failures: 4 })])).mockResolvedValue(info([device()]))
    const remove = vi.spyOn(notificationsApi, 'removeDevice').mockResolvedValue()
    vi.spyOn(notificationsApi, 'addDevice').mockResolvedValue(device())
    expect(await checkPush()).toBe('off')
    const m = await open()
    await m.click(m.find('button', 'pri')[0]!)
    await flush()
    await flush()
    expect(remove).toHaveBeenCalledWith('d1')
    expect(b.sub.unsubscribe).toHaveBeenCalledOnce()
    expect(b.pushManager.subscribe).toHaveBeenCalledOnce()
    expect(pushState.value).toBeNull()
  })

  it('when blocked, shows the steps for this browser and says if it is still blocked', async () => {
    browser({ userAgent: firefox, permission: 'denied' })
    await checkPush()
    const m = await open()
    const text = textOf(m.root)
    expect(text).toContain('Notifications are blocked for Kept in this browser')
    expect(m.find('li').map(textOf)).toEqual([
      'Click the icon at the left of the address bar.',
      'Next to Send notifications, click × to clear Blocked.',
      'Reload the page and choose Turn on notifications.',
    ])
    await m.click(m.find('button', 'pri')[0]!)
    await flush()
    await nextTick()
    expect(textOf(m.root)).toContain("Still blocked here. If you've just changed it, reload the page.")
  })

  it('in Safari on macOS, names this site in the steps', async () => {
    browser({ userAgent: 'Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.1 Safari/605.1.15', permission: 'denied' })
    await checkPush()
    const m = await open()
    expect(m.find('li').map(textOf)).toContain('Find kept.halden.example and set it to Allow.')
  })

  it('on an iPhone outside the Home Screen app: how to add it, and no button that cannot work', async () => {
    browser({ userAgent: iphone })
    await checkPush()
    const m = await open()
    expect(textOf(m.root)).toContain('Add Kept to your Home Screen first')
    expect(m.find('li')).toHaveLength(3)
    expect(m.find('button').map(textOf)).toEqual(['Sign out'])
  })

  it('Sign out stays one click away', async () => {
    browser({ permission: 'default' })
    const logout = vi.spyOn(authApi, 'logout').mockResolvedValue()
    await checkPush()
    const m = await open()
    await m.click(m.find('button').find((b) => textOf(b) === 'Sign out')!)
    await flush()
    expect(logout).toHaveBeenCalledOnce()
    expect(currentUser.value).toBeNull()
    expect(m.router.currentRoute.value.name).toBe('login')
  })
})

describe('in the Kept desktop app', () => {
  const desktopEndpoint = 'https://desktop.kept.invalid/0123abcd'
  const desktopDevice = (over: Partial<PushDevice> = {}) => device({ id: 'dd', label: 'Kept desktop on macOS', endpoint: desktopEndpoint, ...over })

  /** The app's page script (desktop/src-tauri/src/page.js): window.keptDesktop, and the pairing it runs. */
  function desktopApp(paired: string | null, pairsTo: string | null = paired, until: Promise<unknown> = Promise.resolve()) {
    // A WebView2/WKWebView page: no PushManager, so the browser checks would say "unsupported".
    browser({ permission: 'default' })
    vi.stubGlobal('window', { isSecureContext: true, location: { host: 'kept.halden.example' }, matchMedia: () => ({ matches: false }) })
    const app = { version: '0.1.0', platform: 'macos', ready: Promise.resolve({ endpoint: paired }) }
    const pair = vi.fn(async () => {
      await until
      app.ready = Promise.resolve({ endpoint: pairsTo })
      return pairsTo
    })
    vi.stubGlobal('keptDesktop', app)
    vi.stubGlobal('__keptDesktopPair', pair)
    return { app, pair }
  }

  it('lets Kept in when the app is paired and its device is on the list', async () => {
    desktopApp(desktopEndpoint)
    vi.spyOn(notificationsApi, 'get').mockResolvedValue(info([desktopDevice()]))
    expect(await checkPush()).toBeNull()
  })

  it('waits while the app pairs, then lets Kept in, without the browser steps', async () => {
    let paired = () => {}
    const { pair } = desktopApp(null, desktopEndpoint, new Promise<void>((r) => (paired = r)))
    vi.spyOn(notificationsApi, 'get').mockResolvedValue(info([desktopDevice()]))
    expect(await checkPush()).toBe('desktopPairing')
    const m = await open()
    const text = textOf(m.root)
    expect(text).toContain('Connecting the desktop app…')
    expect(text).not.toContain('Turn on notifications')
    expect(m.find('button').map(textOf)).toEqual(['Sign out'])
    expect(pair).toHaveBeenCalled()
    paired()
    await flush()
    await flush()
    expect(pushState.value).toBeNull()
  })

  it('holds Kept while its device is gone from the list or failing (the app stopped collecting)', async () => {
    desktopApp(desktopEndpoint)
    const get = vi.spyOn(notificationsApi, 'get').mockResolvedValue(info([]))
    expect(await checkPush()).toBe('desktopPairing')
    get.mockResolvedValue(info([desktopDevice({ failures: 3 })]))
    expect(await checkDesktopAgain()).toBe('desktopPairing')
    get.mockResolvedValue(info([desktopDevice({ failures: 0 })]))
    expect(await checkDesktopAgain()).toBeNull()
  })

  it('lets people in when the server cannot be asked', async () => {
    desktopApp(desktopEndpoint)
    vi.spyOn(notificationsApi, 'get').mockRejectedValue(new Error('offline'))
    expect(await checkPush()).toBeNull()
  })
})
