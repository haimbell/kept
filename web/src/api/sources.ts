import { request } from './http'
import type { Provider } from './incoming'

/** A text in every UI language, from the server's provider catalog. */
export interface Localized {
  en: string
  he: string
}

/** Picks the text for the UI language, falling back to English. */
export function loc(text: Localized | null | undefined, locale: string): string {
  if (!text) return ''
  return locale.startsWith('he') && text.he ? text.he : text.en
}

export interface ProviderFact {
  label: Localized
  value: Localized
}

/** How to connect it: POST path with body plus consent; the reply is { url } (the provider's sign-in). */
export interface ProviderConnect {
  path: string
  body: Record<string, string> | null
}

/** One source this install can connect (GET /api/sources/providers), with everything the screens draw. */
export interface ProviderInfo {
  provider: Provider
  name: Localized
  /** A web icon name (calendar, email, chat, docs, crm, webhook, inbox, link…). */
  icon: string
  scope: 'org' | 'user'
  needsConsent: boolean
  summary: Localized
  reads: Localized[]
  never: Localized[]
  facts: ProviderFact[]
  connect: ProviderConnect | null
  app: string | null
  /** false: the admin hasn't set up the OAuth app yet. null: no app or unknown. */
  appConfigured: boolean | null
}

export interface ConnectorApp {
  key: string
  name: Localized
  configured: boolean
  docs: string
  providers: Provider[]
}

export interface ProvidersResponse {
  providers: ProviderInfo[]
  /** Admins only. */
  apps: ConnectorApp[]
}

export type ConnectionStatus = 'active' | 'needsAttention' | 'disconnected'

export interface Connection {
  id: string
  provider: Provider
  scope: 'org' | 'user'
  displayName: string
  status: ConnectionStatus
  connectedAt: string
  lastSyncedAt: string | null
  lastError: string | null
  twenty: { baseUrl: string; tierField: string; tierMap: Record<string, string> | null } | null
}

export interface WebhookKey {
  policyId: string
  name: string
  path: string
  status: 'draft' | 'on' | 'off'
}

export interface ConnectionsResponse {
  googleConfigured: boolean
  mailboxPoliciesOn: boolean
  crmConnected: boolean
  mine: Connection[]
  org: Connection[]
  webhooks: WebhookKey[]
}

export interface TwentyInput {
  baseUrl: string
  apiKey?: string
  tierField: string
  tierMap?: Record<string, string> | null
}

export const sourcesApi = {
  providers: () => request<ProvidersResponse>('GET', '/api/sources/providers'),
  connections: () => request<ConnectionsResponse>('GET', '/api/connections'),
  /**
   * Starts the provider's sign-in; the caller sends the browser to the returned URL. returnTo is where the callback
   * lands afterwards (Settings → Connections when left out); the server honours only its own allow-list.
   */
  connect: (info: Pick<ProviderInfo, 'connect'>, consent: boolean, returnTo?: string) => {
    if (!info.connect) throw new Error('This source has no sign-in flow.')
    return request<{ url: string }>('POST', info.connect.path, { ...(info.connect.body ?? {}), consent, ...(returnTo ? { returnTo } : {}) })
  },
  sync: (connectionId: string) => request<{ error: string | null }>('POST', `/api/connections/${connectionId}/sync`),
  disconnect: (connectionId: string) => request<void>('DELETE', `/api/connections/${connectionId}`),
  twenty: (input: TwentyInput) => request<Connection>('PUT', '/api/connections/twenty', input),
}
