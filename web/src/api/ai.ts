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
}

export const aiApi = {
  providers: () => request<AiProvider[]>('GET', '/api/ai/providers'),
  addProvider: (input: AiProviderInput) => request<AiProvider>('POST', '/api/ai/providers', input),
  updateProvider: (id: string, input: AiProviderInput) => request<AiProvider>('PUT', `/api/ai/providers/${id}`, input),
  /**
   * A free check that the stored key works (lists models, no tokens), with the vendor's chat models to pick the
   * default from (empty when they couldn't be listed); the key never comes back.
   */
  testProvider: (id: string) =>
    request<{ ok: boolean; problem: 'rejected' | 'unreachable' | 'failed' | null; models: string[] }>('POST', `/api/ai/providers/${id}/test`),
  removeProvider: (id: string) => request<void>('DELETE', `/api/ai/providers/${id}`),
  settings: () => request<AiSettings>('GET', '/api/ai/settings'),
  saveSettings: (settings: AiSettings) => request<AiSettings>('PUT', '/api/ai/settings', settings),
  spend: (days = 30) => request<AiSpend>('GET', `/api/ai/spend?days=${days}`),
  dismissAlert: (id: string) => request<void>('POST', `/api/ai/alerts/${id}/dismiss`),
}
