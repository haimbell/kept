import { describe, expect, it } from 'vitest'
import type { Connection } from '../api/sources'
import { connectionState } from './connections'
import { callbackOutcome, canAddAnother, groupOrder, isSampleOnly, linkify, orgInstances, scopeGroups, sourceTile, tileChip, tileState, twentyKeysUrl, userInstances } from './gallery'
import { provider, status } from '../test/fixtures'

const conn = (over: Partial<Connection> = {}): Connection => ({
  id: 'c', provider: 'gmail-shared', scope: 'org', displayName: 'support@halden.example', status: 'active', connectedAt: '2026-12-01T00:00:00Z',
  lastSyncedAt: '2026-12-03T08:00:00Z', lastError: null, twenty: null, ...over,
})

describe('gallery tiles', () => {
  it('counts the org’s instances of a provider, and leaves out disconnected ones', () => {
    const list = [conn({ id: 'a' }), conn({ id: 'b', displayName: 'billing@', lastError: 'quota' }), conn({ id: 'c', status: 'disconnected' }), conn({ id: 'd', provider: 'twenty' })]
    const inboxes = orgInstances(list, 'gmail-shared')
    expect(inboxes.map((i) => i.id)).toEqual(['a', 'b'])
    expect(inboxes[1]?.state).toBe('error')
    const row = { info: provider({ provider: 'gmail-shared', scope: 'org', multiple: true }), status: null, state: connectionState(null) }
    const tile = sourceTile(row, inboxes, 'company')
    expect(tile).toMatchObject({ key: 'gmail-shared', kind: 'source', group: 'company', count: 2, countKey: 'inboxes', state: 'error' })
  })

  it('makes the person’s own connection one instance, and none when not connected', () => {
    const s = status()
    expect(userInstances({ info: provider(), status: s, state: connectionState(s) })).toEqual([
      expect.objectContaining({ id: 'c-1', name: 'maya@halden.example', state: 'connected' }),
    ])
    const off = status({ connected: false, connectionId: null })
    expect(userInstances({ info: provider(), status: off, state: connectionState(off) })).toEqual([])
  })

  it('marks sample sources, and a tile as Sample only while every instance is one', () => {
    const s = status({ sample: true })
    const mine = userInstances({ info: provider(), status: s, state: connectionState(s) })
    expect(mine[0]?.sample).toBe(true)
    expect(sourceTile({ info: provider(), status: s, state: connectionState(s) }, mine, 'yours').sample).toBe(true)
    expect(orgInstances([conn({ id: 'crm', provider: 'twenty', sample: true })], 'twenty')[0]?.sample).toBe(true)
    expect(isSampleOnly([{ sample: true }, { sample: false }])).toBe(false)
    expect(isSampleOnly([])).toBe(false)
  })

  it('reads the tile state: needs setup, error, connected, not connected, each with a coloured chip', () => {
    expect(tileState([], true)).toBe('needsSetup')
    expect(tileState([{ state: 'connected' }], true)).toBe('connected')
    expect(tileState([{ state: 'connected' }, { state: 'needsAttention' }])).toBe('error')
    expect(tileState([])).toBe('notConnected')
    expect(tileChip('connected').cls).toBe('ok')
    expect(tileChip('needsSetup').cls).toBe('due')
    expect(tileChip('error').cls).toBe('err')
    expect(tileChip('notConnected').cls).toBe('')
  })

  it('offers Add another only when several are allowed and one exists', () => {
    const one = [{ id: 'a', name: 'x', state: 'connected' as const, lastSyncAt: null, error: null }]
    expect(canAddAnother(provider({ multiple: true }), one)).toBe(true)
    expect(canAddAnother(provider({ multiple: true }), [])).toBe(false)
    expect(canAddAnother(provider(), one)).toBe(false)
  })

  it('puts Apps to set up first while one is missing, last otherwise', () => {
    expect(groupOrder(true)).toEqual(['apps', 'chatbots', 'yours', 'company'])
    expect(groupOrder(false)).toEqual(['chatbots', 'yours', 'company', 'apps'])
  })
})

describe('linkify', () => {
  it('links http(s) URLs in a step and leaves trailing punctuation as text', () => {
    expect(linkify('Create a project: https://console.cloud.google.com/projectcreate. Then go on.')).toEqual([
      { text: 'Create a project: ' },
      { text: 'https://console.cloud.google.com/projectcreate', href: 'https://console.cloud.google.com/projectcreate' },
      { text: '. Then go on.' },
    ])
    expect(linkify('no links here')).toEqual([{ text: 'no links here' }])
    expect(linkify('javascript:alert(1)')).toEqual([{ text: 'javascript:alert(1)' }])
  })
})

describe('twentyKeysUrl', () => {
  it('opens Twenty’s API settings beside the API address', () => {
    expect(twentyKeysUrl('https://api.twenty.com')).toBe('https://app.twenty.com/settings/developers')
    expect(twentyKeysUrl('https://crm.halden.example/')).toBe('https://crm.halden.example/settings/developers')
    expect(twentyKeysUrl('not a url')).toBe('https://app.twenty.com/settings/developers')
  })
})

describe('callbackOutcome', () => {
  it('reads a connection, under the tile it shows as', () => {
    expect(callbackOutcome({ connected: 'gmail' })).toEqual({ about: 'gmail', connected: true, failure: null })
    expect(callbackOutcome({ connected: 'calendar' })).toEqual({ about: 'google-calendar', connected: true, failure: null })
    expect(callbackOutcome({ connected: 'github-app' })).toEqual({ about: 'github', connected: true, failure: null })
  })

  it('reads a failure under the provider’s key, and nothing else', () => {
    expect(callbackOutcome({ slack: 'denied' })).toEqual({ about: 'slack', connected: false, failure: 'denied' })
    expect(callbackOutcome({ provider: 'gmail' })).toBeNull()
    expect(callbackOutcome({})).toBeNull()
  })
})

describe('scopeGroups', () => {
  it('splits Connections into My connections and Admin → Connector apps, with every group in one of them', () => {
    expect(scopeGroups.mine).toEqual(['chatbots', 'yours'])
    expect(scopeGroups.org).toEqual(['company', 'apps'])
    expect([...scopeGroups.mine, ...scopeGroups.org].sort()).toEqual([...groupOrder(false)].sort())
  })
})
