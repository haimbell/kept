import { request } from './http'

export type PolicyStatus = 'draft' | 'on' | 'off'
export type TriggerSource = 'mailbox' | 'webhook' | 'sharedInbox' | 'slack'
export type AssignmentStrategy = 'namedPerson' | 'crmOwner' | 'recipient' | 'roundRobin' | 'leastLoaded' | 'byRole' | 'unassigned'
export type PolicyClock = 'ownerWorkingHours' | 'businessDays'
export type EscalationAudience = 'owner' | 'ownerAndManager' | 'manager'

export const triggerSources: TriggerSource[] = ['mailbox', 'sharedInbox', 'slack', 'webhook']
export const assignmentStrategies: AssignmentStrategy[] = ['crmOwner', 'recipient', 'roundRobin', 'leastLoaded', 'byRole', 'namedPerson', 'unassigned']
export const policyClocks: PolicyClock[] = ['ownerWorkingHours', 'businessDays']
export const escalationAudiences: EscalationAudience[] = ['owner', 'ownerAndManager', 'manager']

export interface EscalationStep {
  atPercent: number
  notify: EscalationAudience
}

export interface PolicyFields {
  name: string
  status: PolicyStatus
  source: TriggerSource
  clientTier: string | null
  checkWording: boolean
  senderFilters: string[]
  sharedInboxConnectionId: string | null
  assignment: AssignmentStrategy
  namedUserId: string | null
  eligibleRole: string | null
  eligibleUserIds: string[]
  backupUserId: string | null
  targetMinutes: number
  deadlineMinutes: number
  clock: PolicyClock
  taskEffortSeconds: number | null
  taskMinBlockMinutes: number
  taskContextId: string | null
  escalation: EscalationStep[]
  /** Its Act now pushes may reach people outside their working hours. */
  notifyOutsideHours: boolean
}

export interface Policy extends PolicyFields {
  id: string
  key: string | null
  hasWebhookSecret: boolean
  webhookPath: string | null
  stats: { triggers: number; withinTargetPercent: number | null; withinDeadlinePercent: number | null }
}

/** The secret is in the reply only when a webhook policy is created or its secret rotated. */
export interface PolicyWithSecret {
  policy: Policy
  webhookSecret: string | null
}

export interface PolicyOptions {
  people: { id: string; name: string; jobRole: string | null }[]
  roles: string[]
  contexts: { id: string; name: string }[]
  tiers: string[]
  sharedInboxes: { id: string; name: string }[]
}

export interface ClientTierRule {
  id: string
  pattern: string
  tier: string
}

export interface ClientTiers {
  rules: ClientTierRule[]
  crm: { connected: boolean; provider: string | null; tierField: string | null; companies: number; people: number }
}

export const newPolicy = (): PolicyFields => ({
  name: '',
  status: 'draft',
  source: 'mailbox',
  clientTier: null,
  checkWording: false,
  senderFilters: [],
  sharedInboxConnectionId: null,
  assignment: 'crmOwner',
  namedUserId: null,
  eligibleRole: null,
  eligibleUserIds: [],
  backupUserId: null,
  targetMinutes: 60,
  deadlineMinutes: 240,
  clock: 'ownerWorkingHours',
  taskEffortSeconds: 1200,
  taskMinBlockMinutes: 30,
  taskContextId: null,
  escalation: [{ atPercent: 75, notify: 'ownerAndManager' }],
  notifyOutsideHours: false,
})

export const policiesApi = {
  list: () => request<Policy[]>('GET', '/api/policies'),
  options: () => request<PolicyOptions>('GET', '/api/policies/options'),
  create: (fields: PolicyFields) => request<PolicyWithSecret>('POST', '/api/policies', fields),
  update: (id: string, fields: PolicyFields) => request<PolicyWithSecret>('PUT', `/api/policies/${id}`, fields),
  rotateSecret: (id: string) => request<PolicyWithSecret>('POST', `/api/policies/${id}/webhook-secret`),
  remove: (id: string) => request<void>('DELETE', `/api/policies/${id}`),
  tiers: () => request<ClientTiers>('GET', '/api/client-tiers'),
  addTier: (pattern: string, tier: string) => request<ClientTierRule>('POST', '/api/client-tiers', { pattern, tier }),
  updateTier: (id: string, pattern: string, tier: string) => request<ClientTierRule>('PUT', `/api/client-tiers/${id}`, { pattern, tier }),
  removeTier: (id: string) => request<void>('DELETE', `/api/client-tiers/${id}`),
}
