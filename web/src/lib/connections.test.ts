import { describe, expect, it } from 'vitest'
import { provider, status } from '../test/fixtures'
import { ago, connectAction, connectionState, sourceRows, stateChip } from './connections'

describe('connectionState', () => {
  it('reads connected, error, needs attention and not connected from the status', () => {
    expect(connectionState(status())).toBe('connected')
    expect(connectionState(status({ error: 'Token expired' }))).toBe('error')
    expect(connectionState(status({ status: 'needsAttention', error: 'Token expired' }))).toBe('needsAttention')
    expect(connectionState(status({ connected: false }))).toBe('notConnected')
    expect(connectionState(null)).toBe('notConnected')
  })

  it('maps each state to the design’s chip', () => {
    expect(stateChip('connected')).toEqual({ cls: 'ok', key: 'connections.state.connected' })
    expect(stateChip('error').cls).toBe('warn')
    expect(stateChip('notConnected').cls).toBe('')
  })
})

describe('connectAction', () => {
  it('goes through consent for a mailbox or chat, straight to sign-in otherwise', () => {
    expect(connectAction(provider())).toBe('consent')
    expect(connectAction(provider({ needsConsent: false }))).toBe('connect')
  })

  it('is unavailable until the admin sets up the app, and absent without a sign-in flow', () => {
    expect(connectAction(provider({ appConfigured: false }))).toBe('unavailable')
    expect(connectAction(provider({ connect: null }))).toBe('none')
  })
})

describe('sourceRows', () => {
  it('lists every catalog provider of the scope, joined with its status, including ones the UI has never heard of', () => {
    const rows = sourceRows(
      [provider(), provider({ provider: 'slack', name: { en: 'Slack', he: 'Slack' } }), provider({ provider: 'twenty', scope: 'org' })],
      [status(), status({ provider: 'twenty', scope: 'org' })],
      'user',
    )
    expect(rows.map((r) => [r.info.provider, r.state])).toEqual([['gmail', 'connected'], ['slack', 'notConnected']])
  })
})

describe('ago', () => {
  it('says how long ago, in the UI language', () => {
    const now = new Date('2026-12-03T08:40:00Z')
    expect(ago('2026-12-03T08:36:00Z', now, 'en')).toMatch(/^4 min/)
    expect(ago('2026-12-03T08:39:50Z', now, 'en')).toBe('this minute')
  })
})
