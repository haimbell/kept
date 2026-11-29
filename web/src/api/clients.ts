import { query, request } from './http'

/** Where a client's tier came from, most explicit first: chosen in Kept, the CRM's tier field, a domain rule, none. */
export type TierSource = 'kept' | 'crm' | 'rule' | 'none'

/** A tier colour: a name the UI maps to its tokens (lib/clients tierTone). */
export type TierColour = 'accent' | 'blue' | 'neutral' | 'green' | 'amber' | 'violet' | 'rose'
export const tierColours: TierColour[] = ['accent', 'blue', 'neutral', 'green', 'amber', 'violet', 'rose']

/** One CRM company (GET /api/clients). */
export interface ClientRow {
  /** The CRM's company id. */
  id: string
  name: string
  domains: string[]
  ownerId: string | null
  ownerName: string | null
  contacts: number
  /** Email threads from them in the last 90 days. */
  threads: number
  tier: string | null
  source: TierSource
  keptTier: string | null
  crmTier: string | null
  ruleTier: string | null
}

/** The CRM behind the list, kept in sync in the background. */
export interface ClientsCrm {
  connected: boolean
  connectionId: string | null
  provider: string | null
  /** The field tiers come from; null when the CRM has none (tiers are then optional, set in Kept). */
  tierField: string | null
  /** True when Kept found the tier field itself. */
  tierFieldDetected: boolean
  /** Null until the first background sync finishes. */
  lastSyncedAt: string | null
  /** Why the last background sync failed, if it did. */
  lastError: string | null
  companies: number
}

export interface ClientsPage {
  crm: ClientsCrm
  total: number
  page: number
  pageSize: number
  items: ClientRow[]
  tierCounts: Record<string, number>
  untiered: number
}

export interface ClientSuggestion {
  tier: string | null
  days: number
  items: { id: string; name: string; contacts: number; threads: number; tier: string | null }[]
}

export interface Tier {
  id: string
  name: string
  colour: TierColour
  position: number
  picks: number
  rules: number
  policies: number
  crm: number
  inUse: boolean
}

export interface TierRule {
  id: string
  pattern: string
  tier: string
}

export interface ClientsQuery {
  search?: string
  /** A tier name, 'any' for every client with a tier (the exceptions), or 'none' for those without. */
  tier?: string
  page?: number
  untieredFirst?: boolean
}

export const clientsApi = {
  list: (q: ClientsQuery = {}) =>
    request<ClientsPage>('GET', `/api/clients${query({ search: q.search || undefined, tier: q.tier || undefined, page: q.page, untieredFirst: q.untieredFirst || undefined })}`),
  suggestion: () => request<ClientSuggestion>('GET', '/api/clients/suggestion'),
  /** Null clears the pick: the CRM field or a rule decides again. */
  setTier: (companyId: string, tier: string | null) => request<ClientRow>('PUT', `/api/clients/${encodeURIComponent(companyId)}/tier`, { tier }),
  setTiers: (companyIds: string[], tier: string | null) => request<{ updated: number; tier: string | null }>('POST', '/api/clients/tier', { companyIds, tier }),
  refresh: () => request<{ error: string | null }>('POST', '/api/clients/refresh'),
  tiers: () => request<Tier[]>('GET', '/api/clients/tiers'),
  addTier: (name: string, colour: TierColour) => request<Tier>('POST', '/api/clients/tiers', { name, colour }),
  updateTier: (id: string, change: { name?: string; colour?: TierColour }) => request<Tier>('PUT', `/api/clients/tiers/${id}`, change),
  removeTier: (id: string) => request<void>('DELETE', `/api/clients/tiers/${id}`),
  rules: () => request<{ rules: TierRule[] }>('GET', '/api/client-tiers').then((r) => r.rules),
  addRule: (pattern: string, tier: string) => request<TierRule>('POST', '/api/client-tiers', { pattern, tier }),
  removeRule: (id: string) => request<void>('DELETE', `/api/client-tiers/${id}`),
}
