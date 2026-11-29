import { request } from './http'

export type AiProviderKind = 'anthropic' | 'openAi' | 'openAiCompatible'
export type BudgetAction = 'notifyOnly' | 'cheaperModel' | 'pauseNonEssential'

/** Every AI feature, in the order the spend screen lists them. Intake is the agent that triages incoming signals. */
export const aiFeatures = ['intake', 'needs-reply', 'recap', 'estimate-hint', 'embedding', 'goal-breakdown', 'push', 'speech'] as const
export type AiFeature = (typeof aiFeatures)[number]

export interface ModelPrice {
  model: string
  inputPerMillion: number
  outputPerMillion: number
  cachedPerMillion: number
  speechPerMillionCharacters: number
}

/**
 * What the last "Test key" said: rejected is 401/403 (wrong, revoked or another vendor's key; AI stays off until it's
 * replaced), unreachable is a network error, timeout, 429 or 5xx (try again), failed anything else.
 */
export type AiKeyStatus = 'untested' | 'ok' | 'rejected' | 'unreachable' | 'failed'
export type AiKeyProblem = 'rejected' | 'unreachable' | 'failed'

export interface AiProvider {
  id: string
  kind: AiProviderKind
  name: string
  endpoint: string | null
  models: string[]
  /** The key's last four characters, or null when no key is stored. */
  keyHint: string | null
  enabledFeatures: string[]
  prices: ModelPrice[]
  enabled: boolean
  createdAt: string
  keyStatus: AiKeyStatus
  keyCheckedAt: string | null
}

/** A model the org uses (or set as a provider's model) that has no price: its spend counts 0 toward the budget. */
export interface UnpricedModel {
  providerId: string
  providerName: string
  model: string
  calls: number
  tokens: number
}

export interface AiKeyCheck {
  ok: boolean
  problem: AiKeyProblem | null
  models: string[]
  /** The provider with the result saved as its key status. */
  provider: AiProvider | null
}

export interface AiProviderInput {
  kind: AiProviderKind
  name: string
  endpoint?: string | null
  /** Write-only. Omit to keep the stored key; an empty string removes it. */
  apiKey?: string | null
  models?: string[]
  enabledFeatures?: string[]
  prices?: ModelPrice[]
  enabled?: boolean
}

export interface AiSettings {
  monthlyBudget: number | null
  perUserMonthlyBudget: number | null
  alertPercent: number
  atLimit: BudgetAction
  keepTextOutOfPrompts: boolean
  featureModels: { feature: string; providerId: string | null; model: string }[]
}

export interface SpendRow {
  key: string
  label: string
  cost: number
  calls: number
}

export interface AiSpend {
  from: string
  to: string
  total: number
  calls: number
  monthSpent: number
  monthlyBudget: number | null
  activePeople: number
  perActivePerson: number
  chatbotTokens: number
  chatbotCalls: number
  byWeek: { weekStart: string; cost: number; partial: boolean }[]
  byFeature: SpendRow[]
  byUser: SpendRow[]
  byModel: SpendRow[]
  byProvider: SpendRow[]
  byGoal: SpendRow[]
  alerts: { id: string; userId: string | null; userName: string | null; month: string; percent: number; spent: number; budget: number; at: string }[]
  unpriced: UnpricedModel[]
}

export const aiApi = {
  providers: () => request<AiProvider[]>('GET', '/api/ai/providers'),
  addProvider: (input: AiProviderInput) => request<AiProvider>('POST', '/api/ai/providers', input),
  updateProvider: (id: string, input: AiProviderInput) => request<AiProvider>('PUT', `/api/ai/providers/${id}`, input),
  /**
   * A free check that the stored key works (lists models, no tokens), with the vendor's chat models to pick the
   * default from (empty when they couldn't be listed); the key never comes back.
   */
  testProvider: (id: string) => request<AiKeyCheck>('POST', `/api/ai/providers/${id}/test`),
  /** Replaces the stored key (encrypted on the server, never returned); the provider is untested until the next check. */
  replaceKey: (id: string, apiKey: string) => request<AiProvider>('PUT', `/api/ai/providers/${id}/key`, { apiKey }),
  /** The admin's price for one model on this provider, replacing any earlier one; counts from now on. */
  setPrice: (id: string, price: ModelPrice) => request<AiProvider>('PUT', `/api/ai/providers/${id}/prices`, price),
  removePrice: (id: string, model: string) => request<AiProvider>('DELETE', `/api/ai/providers/${id}/prices?model=${encodeURIComponent(model)}`),
  /** Kept's own price table. */
  prices: () => request<ModelPrice[]>('GET', '/api/ai/prices'),
  removeProvider: (id: string) => request<void>('DELETE', `/api/ai/providers/${id}`),
  settings: () => request<AiSettings>('GET', '/api/ai/settings'),
  saveSettings: (settings: AiSettings) => request<AiSettings>('PUT', '/api/ai/settings', settings),
  spend: (days = 30) => request<AiSpend>('GET', `/api/ai/spend?days=${days}`),
  dismissAlert: (id: string) => request<void>('POST', `/api/ai/alerts/${id}/dismiss`),
}
