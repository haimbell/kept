import type { SourceAccount, SourceStatus } from '../api/incoming'
import type { Connection, ProviderInfo } from '../api/sources'
import { connectionState, type ConnectionState, type SourceRow } from './connections'

/**
 * The Connections gallery: one tile per app or source, with its state and how many instances it has (two shared
 * inboxes, one Slack workspace), grouped as Chatbots, Yours, Company and Apps to set up. Pure, so the view stays a
 * template and the rules are tested here.
 */
export type TileState = 'connected' | 'needsSetup' | 'notConnected' | 'error'
export type TileGroup = 'apps' | 'chatbots' | 'yours' | 'company'
/** Which drawer the tile opens. */
export type TileKind = 'chatbots' | 'source' | 'twenty' | 'fireflies' | 'webhooks' | 'app'

/** One connection of a source: a mailbox, a workspace, a shared inbox, one of the person's Google accounts. */
export interface Instance {
  id: string
  name: string
  state: ConnectionState
  lastSyncAt: string | null
  error: string | null
  today?: SourceStatus['today'] | null
  /** A sample source: badged Sample. */
  sample?: boolean
  /** A person's own Google account: the account (email), its label and whether it is Private, all editable. */
  account?: { email: string; label: string | null; private: boolean } | null
}

export interface Tile {
  /** Unique on the page: the provider, the app key ("app:slack"), "chatbots" or "webhooks". */
  key: string
  kind: TileKind
  group: TileGroup
  /** The provider or app key, for the brand mark and colour. */
  provider: string
  state: TileState
  count: number
  /** Under gallery.count: what the instances are called ("inboxes", "workspaces"). */
  countKey: string
  /** Every instance is a sample source: the tile says Sample. */
  sample?: boolean
}

/** The person's own connections of a source, as instances: one per account (a work and a personal Gmail). */
export function userInstances(row: SourceRow): Instance[] {
  const s = row.status
  if (!s?.connected || !s.connectionId) return []
  if (s.accounts?.length) {
    return s.accounts.map((a) => ({
      id: a.connectionId,
      name: a.displayName,
      state: connectionState({ connected: true, status: a.status === 'needsAttention' ? 'needsAttention' : 'active', error: a.error }),
      lastSyncAt: a.lastSyncAt,
      error: a.error,
      today: a.today,
      account: a.label === null && !a.private ? null : { email: a.displayName, label: a.label, private: a.private },
      sample: !!a.sample,
    }))
  }
  return [{ id: s.connectionId, name: s.displayName ?? s.name, state: row.state, lastSyncAt: s.lastSyncAt, error: s.error, today: s.today, sample: !!s.sample }]
}

/** "Personal · maya@gmail.com": an account's label and address, or just the address. */
export const accountName = (i: Pick<Instance, 'name' | 'account'>) => (i.account?.label ? `${i.account.label} · ${i.name}` : i.name)

/**
 * Today's strip, one entry per account: a source with two Google accounts shows twice, each with its own state, so
 * "Reconnect maya@gmail.com" names the account that needs it. Other sources stay one entry.
 */
export interface StripEntry {
  key: string
  source: SourceStatus
  /** The account, for a source with several (or a labelled one). */
  account: SourceAccount | null
}

export function stripEntries(sources: SourceStatus[]): StripEntry[] {
  return sources.flatMap((s) =>
    s.accounts && s.accounts.length > 1
      ? s.accounts.map((a) => ({
          key: `${s.provider}:${a.connectionId}`,
          account: a,
          source: { ...s, connectionId: a.connectionId, displayName: a.displayName, status: a.status, lastSyncAt: a.lastSyncAt, error: a.error, today: a.today, sample: !!a.sample },
        }))
      : [{ key: s.provider, source: s, account: s.accounts?.[0] ?? null }],
  )
}

/** The org's connections of one provider (shared inboxes, the CRM), as instances. */
export function orgInstances(connections: Connection[], provider: string): Instance[] {
  return connections
    .filter((c) => c.provider === provider && c.status !== 'disconnected')
    .map((c) => ({
      id: c.id,
      name: c.displayName,
      state: connectionState({ connected: true, status: c.status === 'needsAttention' ? 'needsAttention' : 'active', error: c.lastError }),
      lastSyncAt: c.lastSyncedAt,
      error: c.lastError,
      sample: !!c.sample,
    }))
}

/** A tile's state: an app still to set up (and nothing connected) first, then any broken instance, then whether any exists. */
export function tileState(instances: Pick<Instance, 'state'>[], needsSetup = false): TileState {
  if (needsSetup && instances.length === 0) return 'needsSetup'
  if (instances.some((i) => i.state === 'error' || i.state === 'needsAttention')) return 'error'
  return instances.length > 0 ? 'connected' : 'notConnected'
}

/** The chip's class (design: .chip.ok, .chip.due, .chip.warn, plain) and label key. */
export function tileChip(state: TileState): { cls: string; key: string } {
  switch (state) {
    case 'connected': return { cls: 'ok', key: 'gallery.state.connected' }
    case 'needsSetup': return { cls: 'due', key: 'gallery.state.needsSetup' }
    case 'error': return { cls: 'err', key: 'gallery.state.error' }
    default: return { cls: '', key: 'gallery.state.notConnected' }
  }
}

const countKeys: Record<string, string> = {
  'gmail-shared': 'inboxes',
  slack: 'workspaces',
  github: 'repos',
  twenty: 'workspaces',
  fireflies: 'workspaces',
  confluence: 'accounts',
  gmail: 'mailboxes',
  'google-calendar': 'calendars',
  webhook: 'webhooks',
  chatbots: 'chatbots',
}

/** What a provider's instances are called, under gallery.count. */
export const countKey = (provider: string) => countKeys[provider] ?? 'connections'

/** Whether Connections offers "Add another" (another account, another inbox): the catalog says several can exist, and one already does. */
export const canAddAnother = (info: Pick<ProviderInfo, 'multiple' | 'connect'>, instances: Instance[]) =>
  !!info.multiple && !!info.connect && instances.length > 0

/** Connected, and only through sample sources. */
export const isSampleOnly = (instances: Pick<Instance, 'sample'>[]) => instances.length > 0 && instances.every((i) => i.sample)

export function sourceTile(row: SourceRow, instances: Instance[], group: TileGroup): Tile {
  const p = row.info.provider
  return { key: p, kind: 'source', group, provider: p, state: tileState(instances, row.info.appConfigured === false), count: instances.length, countKey: countKey(p),
    sample: isSampleOnly(instances) }
}

/** Groups in page order. While an OAuth app is missing, the admin's next step is to set it up, so that group comes first. */
export function groupOrder(appsMissing: boolean): TileGroup[] {
  return appsMissing ? ['apps', 'chatbots', 'yours', 'company'] : ['chatbots', 'yours', 'company', 'apps']
}

/** The groups each Connections screen shows: My connections, and Admin → Connector apps. */
export const scopeGroups: Record<'mine' | 'org', TileGroup[]> = { mine: ['chatbots', 'yours'], org: ['company', 'apps'] }

/**
 * What a connector's OAuth callback said in the query: ?connected=gmail, or a failure under the provider's key
 * (?google=denied). `about` is the tile it concerns (the GitHub App's install is GitHub's tile). Null for no callback.
 */
export function callbackOutcome(query: Record<string, unknown>): { about: string; connected: boolean; failure: string | null } | null {
  const alias = (key: string) => ({ calendar: 'google-calendar', 'github-app': 'github' } as Record<string, string>)[key] ?? key
  if (typeof query.connected === 'string') return { about: alias(query.connected), connected: true, failure: null }
  const failure = Object.entries(query).find((e): e is [string, string] => typeof e[1] === 'string' && ['denied', 'failed', 'scope', 'invalid'].includes(e[1]))
  return failure ? { about: alias(failure[0]), connected: false, failure: failure[1] } : null
}

/** Brand colours for the tiles' tint and icon. Unknown providers use the accent. */
const brands: Record<string, string> = {
  slack: '#611f69',
  gmail: '#c5221f',
  'gmail-shared': '#b3261e',
  'google-calendar': '#1a73e8',
  google: '#1a73e8',
  confluence: '#1868db',
  atlassian: '#1868db',
  twenty: '#4338ca',
  fireflies: '#7c3aed',
  github: '#24292f',
  webhook: '#c2410c',
  chatbots: '#7c3aed',
}

/** The brand colour, and a soft tint of it for the tile (CSS variables --brand and --brand-bg). */
export function brandStyle(provider: string): Record<string, string> {
  const brand = brands[provider] ?? 'var(--accent)'
  return { '--brand': brand, '--brand-bg': `color-mix(in srgb, ${brand} 12%, var(--surface))` }
}

/** Splits text into plain parts and links, so a step's URL is clickable. Only http(s). */
export function linkify(text: string): { text: string; href?: string }[] {
  const parts: { text: string; href?: string }[] = []
  const re = /https?:\/\/[^\s)]+[^\s).,;:]/g
  let last = 0
  for (const m of text.matchAll(re)) {
    if (m.index > last) parts.push({ text: text.slice(last, m.index) })
    parts.push({ text: m[0], href: m[0] })
    last = m.index + m[0].length
  }
  if (last < text.length) parts.push({ text: text.slice(last) })
  return parts
}

/** Where to create a Twenty API key: the app beside the API address (api.twenty.com → app.twenty.com). */
export function twentyKeysUrl(baseUrl: string | null | undefined): string {
  let origin = 'https://app.twenty.com'
  try {
    const url = new URL(baseUrl || origin)
    origin = url.hostname === 'api.twenty.com' ? 'https://app.twenty.com' : url.origin
  } catch {
    // Not a URL yet (the admin is typing): the cloud app.
  }
  return `${origin}/settings/developers`
}

const appProviders: Record<string, string> = { slack: 'Slack', google: 'Google Cloud', atlassian: 'Atlassian', github: 'GitHub' }

/** The provider an app is registered with, for "Open Slack…" and "Create the GitHub app". */
export const appProviderName = (key: string, fallback: string) => appProviders[key] ?? fallback
