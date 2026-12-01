import { afterEach, describe, expect, it, vi } from 'vitest'
import { item, status } from '../test/fixtures'
import { useIncoming } from './useIncoming'

type Call = { method: string; url: string; body: unknown }

/** A fake API: answers by method and path, and records every call. */
function fakeApi(routes: Record<string, (body: unknown) => unknown>) {
  const calls: Call[] = []
  vi.stubGlobal('fetch', async (url: string, init: RequestInit) => {
    const method = init.method ?? 'GET'
    const body = init.body ? JSON.parse(init.body as string) : undefined
    calls.push({ method, url, body })
    const handler = routes[`${method} ${url.split('?')[0]}`]
    if (!handler) return new Response('{}', { status: 500, headers: { 'content-type': 'application/json' } })
    const result = handler(body)
    return result === undefined ? new Response(null, { status: 204 }) : new Response(JSON.stringify(result), { status: 200, headers: { 'content-type': 'application/json' } })
  })
  return calls
}

afterEach(() => vi.unstubAllGlobals())

describe('useIncoming', () => {
  const page = (items = [item()]) => ({ items, page: 1, pageSize: 50, hasMore: false })

  it('loads what came in today and the sources status', async () => {
    const calls = fakeApi({ 'GET /api/incoming': () => page(), 'GET /api/sources/status': () => ({ sources: [status()], team: [] }) })
    const feed = useIncoming()
    await feed.load()
    expect(calls.find((c) => c.url.startsWith('/api/incoming'))?.url).toContain('today=true')
    expect(feed.items.value).toHaveLength(1)
    expect(feed.status.value?.sources[0]?.provider).toBe('gmail')
  })

  it('Not relevant sends the feedback and replaces the item with the server’s copy', async () => {
    const dropped = item({ feedback: 'notRelevant', work: { ...item().work!, status: 'dropped' } })
    const calls = fakeApi({
      'GET /api/incoming': () => page(),
      'GET /api/sources/status': () => ({ sources: [], team: [] }),
      'POST /api/incoming/i-1/feedback': () => ({ item: dropped, rule: null, effect: 'dropped' }),
    })
    const feed = useIncoming()
    await feed.load()

    expect(await feed.feedback(feed.items.value[0]!, 'notRelevant')).toBe('dropped')
    expect(calls.at(-1)).toMatchObject({ method: 'POST', url: '/api/incoming/i-1/feedback', body: { kind: 'notRelevant' } })
    expect(feed.items.value[0]?.feedback).toBe('notRelevant')
    expect(feed.items.value[0]?.work?.status).toBe('dropped')
    expect(feed.effects.value['i-1']).toBe('dropped')
    expect(feed.busy.value).toBeNull()
  })

  it('Not now and Wrong send their own kind', async () => {
    const calls = fakeApi({
      'GET /api/incoming': () => page([item(), item({ id: 'i-2', outcome: 'ignored', work: null })]),
      'GET /api/sources/status': () => ({ sources: [], team: [] }),
      'POST /api/incoming/i-1/feedback': (b) => ({ item: item({ feedback: 'notNow' }), rule: null, effect: (b as { kind: string }).kind === 'notNow' ? 'deferred' : 'x' }),
      'POST /api/incoming/i-2/feedback': () => ({ item: item({ id: 'i-2', feedback: 'wrong', outcome: 'created' }), rule: null, effect: 'created' }),
    })
    const feed = useIncoming()
    await feed.load()
    expect(await feed.feedback(feed.items.value[0]!, 'notNow')).toBe('deferred')
    expect(await feed.feedback(feed.items.value[1]!, 'wrong')).toBe('created')
    expect(calls.filter((c) => c.method === 'POST').map((c) => (c.body as { kind: string }).kind)).toEqual(['notNow', 'wrong'])
    expect(feed.items.value[1]?.outcome).toBe('created')
  })

  it('keeps the item as it was when the action fails', async () => {
    fakeApi({ 'GET /api/incoming': () => page(), 'GET /api/sources/status': () => ({ sources: [], team: [] }) })
    const feed = useIncoming()
    await feed.load()
    expect(await feed.feedback(feed.items.value[0]!, 'notRelevant')).toBe('failed')
    expect(feed.items.value[0]?.feedback).toBe('none')
    expect(feed.effects.value['i-1']).toBe('failed')
  })

  it('confirms a done-in-source suggestion, or keeps the task open', async () => {
    const calls = fakeApi({
      'GET /api/incoming': () => page([item({ suggestDone: true }), item({ id: 'i-2', suggestDone: true })]),
      'GET /api/sources/status': () => ({ sources: [], team: [] }),
      'POST /api/incoming/i-1/done': () => undefined,
      'POST /api/incoming/i-2/keep-open': () => undefined,
    })
    const feed = useIncoming()
    await feed.load()
    await feed.confirmDone(feed.items.value[0]!)
    await feed.keepOpen(feed.items.value[1]!)
    expect(calls.filter((c) => c.method === 'POST').map((c) => c.url)).toEqual(['/api/incoming/i-1/done', '/api/incoming/i-2/keep-open'])
    expect(feed.items.value.map((i) => [i.suggestDone, i.work?.status])).toEqual([[false, 'done'], [false, 'open']])
  })
})
