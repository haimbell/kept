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
  sources: { clientId: AppSource; clientSecret: AppSource; signingSecret: AppSource }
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
}

/** Empty or missing fields keep what is saved. */
export interface ConnectorAppInput {
  clientId?: string
  clientSecret?: string
  signingSecret?: string
}

export const connectorAppsApi = {
  list: () => request<ConnectorAppView[]>('GET', '/api/connector-apps'),
  save: (key: string, input: ConnectorAppInput) => request<ConnectorAppView>('PUT', `/api/connector-apps/${encodeURIComponent(key)}`, input),
  remove: (key: string) => request<void>('DELETE', `/api/connector-apps/${encodeURIComponent(key)}`),
}

export type AppField = 'clientId' | 'clientSecret' | 'signingSecret'

/** The fields this app has, in form order. */
export const appFields = (app: ConnectorAppView): AppField[] =>
  app.hasSigningSecret === null ? ['clientId', 'clientSecret'] : ['clientId', 'clientSecret', 'signingSecret']

/** Set up, partly set up (something saved or set, not enough to connect), or not at all. */
export function appState(app: ConnectorAppView): 'ready' | 'incomplete' | 'missing' {
  if (app.configured) return 'ready'
  return app.clientId || app.hasSecret || app.hasSigningSecret ? 'incomplete' : 'missing'
}

/** Whether every field comes from the environment, so there is nothing to edit here. */
export const allFromEnvironment = (app: ConnectorAppView) => appFields(app).every((f) => app.sources[f] === 'environment')

/** Whether anything was saved here (so "Remove" has something to remove). */
export const hasSaved = (app: ConnectorAppView) => appFields(app).some((f) => app.sources[f] === 'database')
