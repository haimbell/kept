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
  /** Several connections of it can exist side by side (shared inboxes), so Connections offers "Add another". */
  multiple?: boolean
}

export interface ConnectorApp {
  key: string
  name: Localized
  configured: boolean
  docs: string
  providers: Provider[]
  assist?: AppAssist | null
}

/**
 * How the admin registers an app with the provider, fastest first. manifestLink: one link opens the provider with
 * Kept's settings filled in (Slack). manifestPost: Kept's startPath returns a form that posts a manifest (GitHub
 * Apps). guided: numbered steps with deep links.
 */
export type AssistKind = 'manifestLink' | 'manifestPost' | 'guided'

/** A value pasted into the provider's console exactly as shown (a redirect URL, the scopes, the app name). */
export interface AssistValue {
  label: Localized
  value: string
}

/** The guided setup for an app, with the values computed from this install's own address. */
export interface AppAssist {
  kind: AssistKind
  /** The provider page the primary action opens (manifestLink, guided). */
  url?: string | null
  /** manifestPost: a Kept endpoint the browser navigates to; it auto-submits the manifest to the provider. */
  startPath?: string | null
  /** In order. A step may carry a URL in its text; the UI links it. */
  steps: Localized[]
  values: AssistValue[]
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
  /** tierField: the admin's pick, null when Kept detects it (detectedTierField; null there too: the CRM has none). */
  twenty: {
    /** Where Kept calls Twenty's API. */
    baseUrl: string
    /** Where people open Twenty, when it differs from baseUrl; null: links follow baseUrl. */
    linkUrl: string | null
    tierField: string | null
    tierMap: Record<string, string> | null
    detectedTierField: string | null
    /** Companies and people Twenty added from its email and calendar sync count as clients. */
    includeAutoCreated: boolean
    tasks: TwentyTasks
    /** Whether Twenty tells Kept its changes as they happen (#163). */
    webhook?: TwentyWebhook | null
  } | null
  /** Fireflies (admins): whose key it is and what the last read found; counts are null until the first read. */
  fireflies?: { account: string | null; meetings: number | null; items: number | null; assigned: number | null; readAt: string | null } | null
  /** A Google account's name ("Work", "Personal"); null for other connections. */
  label?: string | null
  /** What comes through it is the person's alone: others see only busy time. */
  private?: boolean
  /** A sample source ("Try with sample data"): shown with a Sample badge. */
  sample?: boolean
}

/** A person's change to their own Google account (its Gmail and Calendar together). */
export interface ConnectionUpdate {
  label?: string
  private?: boolean
}

/** Which Google account to sign in to: the one to reconnect, or another one (Google's account chooser). */
export interface ConnectOptions {
  account?: string
  another?: boolean
}

/** Twenty tasks for the admin: on or off for the org, and what the last read found (null until tasks were read). */
export interface TwentyTasks {
  enabled: boolean
  /** Open tasks in the workspace, assigned or not. */
  open: number | null
  /** Of those, the ones assigned to people in Kept: each is that person's work. */
  assigned: number | null
  readAt: string | null
  /** Why the last tasks read failed; clients still synced. */
  error: string | null
}

/** Twenty's webhook to Kept. url and secret only while it isn't registered: the admin adds it in Twenty by hand. */
export interface TwentyWebhook {
  registered: boolean
  /** When Twenty last sent a change; null: never. */
  lastEventAt: string | null
  /** Why Kept couldn't register it. */
  error: string | null
  url: string | null
  secret: string | null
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
  /** Optional: where people open Twenty, when Kept reaches it at another address. Empty: links follow baseUrl. */
  linkUrl?: string | null
  apiKey?: string
  /** Empty: Kept finds it, and a CRM without one is fine. */
  tierField?: string | null
  tierMap?: Record<string, string> | null
  /** Off: what Twenty added from email and calendar counts only once marked (an owner, a tier). Left out keeps what was set. */
  includeAutoCreated?: boolean
  /** Tasks on or off; left out keeps what was set (on for a new connection). */
  tasks?: boolean
}

/** The admin's Slack settings, org-wide: ignored channels, bots, reminders, and how long a DM or mention waits before it counts. */
export interface SlackSettings {
  ignoredChannels: string[]
  countBots: boolean
  reminders: boolean
  unreadWaitMinutes: number
  readWaitMinutes: number
}

export const slackApi = {
  /** settings is null for anyone but an admin. */
  info: () => request<{ configured: boolean; settings: SlackSettings | null }>('GET', '/api/connections/slack'),
  save: (settings: SlackSettings) => request<SlackSettings>('PUT', '/api/connections/slack/settings', settings),
}

export const sourcesApi = {
  providers: () => request<ProvidersResponse>('GET', '/api/sources/providers'),
  connections: () => request<ConnectionsResponse>('GET', '/api/connections'),
  /**
   * Starts the provider's sign-in; the caller sends the browser to the returned URL. returnTo is where the callback
   * lands afterwards (Settings → Connections when left out); the server honours only its own allow-list.
   */
  connect: (info: Pick<ProviderInfo, 'connect'>, consent: boolean, returnTo?: string, options: ConnectOptions = {}) => {
    if (!info.connect) throw new Error('This source has no sign-in flow.')
    return request<{ url: string }>('POST', info.connect.path, {
      ...(info.connect.body ?? {}),
      consent,
      ...(returnTo ? { returnTo } : {}),
      ...(options.account ? { account: options.account } : {}),
      ...(options.another ? { another: true } : {}),
    })
  },
  update: (connectionId: string, update: ConnectionUpdate) => request<Connection>('PATCH', `/api/connections/${connectionId}`, update),
  sync: (connectionId: string) => request<{ error: string | null }>('POST', `/api/connections/${connectionId}/sync`),
  disconnect: (connectionId: string) => request<void>('DELETE', `/api/connections/${connectionId}`),
  twenty: (input: TwentyInput) => request<Connection>('PUT', '/api/connections/twenty', input),
  twentyTasks: (enabled: boolean) => request<Connection>('PUT', '/api/connections/twenty/tasks', { enabled }),
  /** Checked with Fireflies before it is saved; empty keeps the saved key. */
  fireflies: (apiKey: string | undefined) => request<Connection>('PUT', '/api/connections/fireflies', { apiKey }),
}
