import { describe, expect, it, vi } from 'vitest'
import source from '../../public/sw.js?raw'

/**
 * public/sw.js run against a stand-in for the service worker global: what a push shows (a check-in's buttons) and
 * what a click does (posts the answer with its token, or opens Kept).
 */

interface Shown { title: string; options: Record<string, unknown> }

function worker(opts: { maxActions?: number; fetch?: (url: string, init: RequestInit) => Promise<Response> } = {}) {
  const handlers: Record<string, (event: unknown) => void> = {}
  const shown: Shown[] = []
  const opened: string[] = []
  const pending: Promise<unknown>[] = []
  const fetches: { url: string; body: unknown }[] = []
  const self = {
    addEventListener: (type: string, fn: (event: unknown) => void) => (handlers[type] = fn),
    skipWaiting: () => undefined,
    location: { origin: 'https://kept.example.com' },
    Notification: opts.maxActions === undefined ? undefined : { maxActions: opts.maxActions },
    registration: { showNotification: async (title: string, options: Record<string, unknown>) => void shown.push({ title, options }) },
    clients: { claim: async () => undefined, matchAll: async () => [], openWindow: async (url: string) => void opened.push(url) },
  }
  const fetchFn = async (url: string, init: RequestInit) => {
    fetches.push({ url, body: JSON.parse(String(init.body)) })
    return opts.fetch ? opts.fetch(url, init) : new Response(JSON.stringify({ text: '✓ Started 09:32', url: '/today?task=t1' }), { status: 200 })
  }
  new Function('self', 'fetch', source)(self, fetchFn)
  const waitUntil = (p: Promise<unknown>) => void pending.push(p)
  return {
    shown,
    opened,
    fetches,
    async push(data: unknown) {
      handlers.push!({ data: { json: () => data, text: () => JSON.stringify(data) }, waitUntil })
      await Promise.all(pending)
    },
    async click(action: string, data: unknown) {
      handlers.notificationclick!({ action, notification: { close: vi.fn(), data }, waitUntil })
      // Each await may add more waits (the answer, then the confirmation).
      for (let i = 0; i < pending.length; i++) await pending[i]
    },
  }
}

const checkIn = {
  title: 'Acme renewal prep — starting now?',
  body: 'Planned 10:00–11:00',
  url: '/today?task=t1',
  tag: 'kept-checkin',
  type: 'CheckIn',
  token: 'tok-123',
  actions: [
    { action: 'start', title: 'Start' },
    { action: 'later15', title: 'In 15 min' },
    { action: 'skip', title: 'Skip today' },
  ],
}

describe('the service worker', () => {
  it("shows a check-in's answer buttons, as many as the browser allows, and keeps it on screen", async () => {
    const sw = worker({ maxActions: 2 })
    await sw.push(checkIn)
    const [n] = sw.shown
    expect(n!.title).toBe('Acme renewal prep — starting now?')
    expect(n!.options.actions).toEqual([{ action: 'start', title: 'Start' }, { action: 'later15', title: 'In 15 min' }])
    expect(n!.options.requireInteraction).toBe(true)
    expect(n!.options.data).toMatchObject({ url: '/today?task=t1', token: 'tok-123' })
  })

  it('shows no buttons for an ordinary push', async () => {
    const sw = worker({ maxActions: 2 })
    await sw.push({ title: 'Needs you · Globex', body: 'x', url: '/today', tag: 'kept-needs', type: 'NeedsYou' })
    expect(sw.shown[0]!.options.actions).toEqual([])
    expect(sw.shown[0]!.options.requireInteraction).toBe(false)
  })

  it('posts the chosen answer with the token, then shows what happened', async () => {
    const sw = worker()
    await sw.push(checkIn)
    await sw.click('start', sw.shown[0]!.options.data)
    expect(sw.fetches).toEqual([{ url: '/api/check-ins/answer', body: { token: 'tok-123', action: 'start' } }])
    expect(sw.shown[1]!.title).toBe('✓ Started 09:32')
    expect(sw.opened).toEqual([])
  })

  it('opens Kept on the task when the answer is refused (used or expired) or the network is down', async () => {
    const refused = worker({ fetch: async () => new Response('{}', { status: 410 }) })
    await refused.push(checkIn)
    await refused.click('start', refused.shown[0]!.options.data)
    expect(refused.opened).toEqual(['/today?task=t1'])

    const offline = worker({ fetch: async () => { throw new TypeError('offline') } })
    await offline.push(checkIn)
    await offline.click('skip', offline.shown[0]!.options.data)
    expect(offline.opened).toEqual(['/today?task=t1'])
  })

  it('opens Kept for a tap on the body (iOS has no buttons) and for "Pick another time"', async () => {
    const sw = worker()
    await sw.push(checkIn)
    await sw.click('', sw.shown[0]!.options.data)
    expect(sw.opened).toEqual(['/today?task=t1'])
    expect(sw.fetches).toEqual([])

    await sw.push({ ...checkIn, actions: [{ action: 'push', title: 'Yes' }, { action: 'pick', title: 'Pick another time', open: '/today?task=t2' }] })
    await sw.click('pick', sw.shown[1]!.options.data)
    expect(sw.opened).toEqual(['/today?task=t1', '/today?task=t2'])
    expect(sw.fetches).toEqual([])
  })

  it("posts a waiting task's Accept to the acceptance endpoint, and replaces the last reminder", async () => {
    const sw = worker({ fetch: async () => new Response(JSON.stringify({ text: '✓ Accepted, by 14:00', url: '/today?attention=a:t3' }), { status: 200 }) })
    const waiting = {
      title: 'Still waiting for you · Q1 partner report',
      body: 'From Dana, whenever you have a moment: accept, pick a time, or say if you can\'t by then',
      url: '/today?attention=a:t3&from=push',
      tag: 'kept-waiting',
      type: 'NeedsYou',
      token: 'tok-456',
      answerPath: '/api/acceptance/answer',
      actions: [{ action: 'accept', title: 'Accept' }, { action: 'pick', title: 'Pick a time', open: '/today?attention=a:t3&from=push&pick=1' }],
    }
    await sw.push(waiting)
    expect(sw.shown[0]!.options).toMatchObject({ tag: 'kept-waiting', renotify: true, requireInteraction: false })
    await sw.click('accept', sw.shown[0]!.options.data)
    expect(sw.fetches).toEqual([{ url: '/api/acceptance/answer', body: { token: 'tok-456', action: 'accept' } }])
    expect(sw.shown[1]!.title).toBe('✓ Accepted, by 14:00')

    await sw.click('pick', sw.shown[0]!.options.data)
    expect(sw.opened).toEqual(['/today?attention=a:t3&from=push&pick=1'])

    // Only Kept's own answer endpoints: anything else posts to check-ins, which refuses a token it doesn't know.
    const odd = worker()
    await odd.push({ ...waiting, answerPath: 'https://evil.example/collect' })
    await odd.click('accept', odd.shown[0]!.options.data)
    expect(odd.fetches[0]!.url).toBe('/api/check-ins/answer')
  })

  it("posts a routine's Accept to the routines endpoint, and Open goes to it in Needs attention", async () => {
    const sw = worker({ fetch: async () => new Response(JSON.stringify({ text: '✓ Routine accepted', url: '/today?attention=r:r1' }), { status: 200 }) })
    const routine = {
      title: 'Needs you · Issue invoices to all clients',
      body: 'Dana Levi gave you a routine: monthly by the 3rd · 3 h',
      url: '/today?attention=r:r1&from=push',
      tag: 'kept-routine:r1',
      type: 'NeedsYou',
      token: 'tok-789',
      answerPath: '/api/routines/answer',
      actions: [{ action: 'accept', title: 'Accept' }, { action: 'open', title: 'Open in Kept', open: '/today?attention=r:r1&from=push' }],
    }
    await sw.push(routine)
    expect(sw.shown[0]!.options.actions).toEqual([{ action: 'accept', title: 'Accept' }, { action: 'open', title: 'Open in Kept' }])
    await sw.click('accept', sw.shown[0]!.options.data)
    expect(sw.fetches).toEqual([{ url: '/api/routines/answer', body: { token: 'tok-789', action: 'accept' } }])
    expect(sw.shown[1]!.title).toBe('✓ Routine accepted')

    await sw.click('open', sw.shown[0]!.options.data)
    expect(sw.opened).toEqual(['/today?attention=r:r1&from=push'])
  })

  it('never opens a page outside Kept from a button', async () => {
    const sw = worker()
    await sw.push({ ...checkIn, actions: [{ action: 'pick', title: 'Pick', open: 'https://evil.example/' }] })
    await sw.click('pick', sw.shown[0]!.options.data)
    expect(sw.opened).toEqual(['/today'])
  })
})
