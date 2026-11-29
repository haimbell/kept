import { request } from './http'
import type { Provider } from './incoming'
import type { AppAssist, Localized } from './sources'

/** Where a credential comes from: the server's environment (wins, read-only here), the app saved here, or unset. */
export type AppSource = 'environment' | 'database' | null

/** An OAuth app as an admin sees it (GET /api/connector-apps). Never carries a secret, only whether one is set. */
export interface ConnectorAppView {
  key: 'google' | 'slack' | 'atlassian' | 'github' | string
  name: Localized
  configured: boolean
  providers: Provider[]
  clientId: string | null
  hasSecret: boolean
  /** Slack's signing secret or the GitHub App's webhook secret; null for apps without one. */
  hasSigningSecret: boolean | null
  sources: { clientId: AppSource; clientSecret: AppSource; signingSecret: AppSource; botToken?: AppSource }
  /** The redirect (callback) URL to register with the provider. */
  redirectUri: string
  /** Slack: the Events API request URL. GitHub: the webhook URL. */
  eventsUrl: string | null
  scopes: string[]
  docs: string
  consoleUrl: string
  updatedAt: string | null
  /** The fastest way to register it with the provider; null when none is known. */
  assist?: AppAssist | null
  /** Slack only: the optional Kept bot that DMs people the check-ins and alerts they turn on. */
  bot?: SlackBot | null
}

/** Slack's optional bot: whether its token is saved, the Interactivity URL to paste, and whether Slack can reach Kept. */
export interface SlackBot {
  hasBotToken: boolean
  interactivityUrl: string
  publicUrl: string
  /** Kept is on a public https address: Slack can deliver button clicks. */
  reachable: boolean
  scopes: string[]
}

/** Empty or missing fields keep what is saved. */
export interface ConnectorAppInput {
  clientId?: string
  clientSecret?: string
  signingSecret?: string
  botToken?: string
}

export const connectorAppsApi = {
  list: () => request<ConnectorAppView[]>('GET', '/api/connector-apps'),
  save: (key: string, input: ConnectorAppInput) => request<ConnectorAppView>('PUT', `/api/connector-apps/${encodeURIComponent(key)}`, input),
  remove: (key: string) => request<void>('DELETE', `/api/connector-apps/${encodeURIComponent(key)}`),
}

export type AppField = 'clientId' | 'clientSecret' | 'signingSecret' | 'botToken'

/** The fields this app has, in form order. Slack's bot token is optional and last. */
export const appFields = (app: ConnectorAppView): AppField[] => {
  const fields: AppField[] = app.hasSigningSecret === null ? ['clientId', 'clientSecret'] : ['clientId', 'clientSecret', 'signingSecret']
  return app.bot ? [...fields, 'botToken'] : fields
}

/** Set up, partly set up (something saved or set, not enough to connect), or not at all. */
export function appState(app: ConnectorAppView): 'ready' | 'incomplete' | 'missing' {
  if (app.configured) return 'ready'
  return app.clientId || app.hasSecret || app.hasSigningSecret ? 'incomplete' : 'missing'
}

/** Whether every field comes from the environment, so there is nothing to edit here. */
export const allFromEnvironment = (app: ConnectorAppView) => appFields(app).every((f) => app.sources[f] === 'environment')

/** Whether a field has a value, set here or on the server (secrets: only whether one is saved). */
export function fieldIsSet(app: ConnectorAppView, f: AppField): boolean {
  if (f === 'clientId') return !!app.clientId
  if (f === 'clientSecret') return app.hasSecret
  if (f === 'signingSecret') return !!app.hasSigningSecret
  return !!app.bot?.hasBotToken
}

/** Whether anything was saved here (so "Remove" has something to remove). */
export const hasSaved = (app: ConnectorAppView) => appFields(app).some((f) => app.sources[f] === 'database')
