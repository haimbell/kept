import { request } from './http'

/** A Confluence Cloud site the person's Atlassian grant covers. */
export interface ConfluenceSite {
  id: string
  name: string
  url: string
}

export interface ConfluenceConnection {
  id: string
  status: 'active' | 'needsAttention' | 'disconnected'
  displayName: string
  /** Null until the person picks a site (their account has several). */
  site: ConfluenceSite | null
  sites: ConfluenceSite[]
  lastSyncedAt: string | null
}

export interface ConfluenceStatus {
  /** The workspace has an Atlassian app (Atlassian__ClientId/Secret). */
  configured: boolean
  connection: ConfluenceConnection | null
}

/**
 * Confluence Cloud, each person connects their own account. Start returns Atlassian's consent URL; the callback comes
 * back to /settings/connections with ?connected=confluence, or ?confluence=pickSite|denied|scope|noSite|failed|invalid.
 * Disconnect is the generic DELETE /api/connections/{id}.
 */
export const confluenceApi = {
  status: () => request<ConfluenceStatus>('GET', '/api/connections/confluence'),
  start: (site?: string) => request<{ url: string }>('POST', '/api/connections/confluence/start', { consent: true, site }),
  pickSite: (siteId: string) => request<ConfluenceConnection>('PUT', '/api/connections/confluence/site', { siteId }),
}
