import { query, request } from './http'

/** Provider names as the API sends them: gmail, gmail-shared, google-calendar, webhook, twenty, slack, confluence, github, jira… */
export type Provider = string

export type SignalKind =
  | 'messageAwaitingReply'
  | 'mention'
  | 'actionItem'
  | 'reviewRequest'
  | 'assignedIssue'
  | 'routine'
  | 'meeting'
  | 'signup'
  | 'other'

export type SignalUrgency = 'low' | 'normal' | 'high'

/** What intake did: created work, linked it to existing work, ignored it (see reason), or left it on the calendar. */
export type IntakeOutcome = 'pending' | 'created' | 'linked' | 'ignored' | 'calendar'

export type IntakeDecider = 'rule' | 'policy' | 'ai' | 'fallback' | 'personRule'

export type IntakeFeedback = 'none' | 'notRelevant' | 'notNow' | 'wrong'

export type IntakeRuleScope = 'auto' | 'channel' | 'sender' | 'kind'

/** A source chip with its deep link. Title is outside text: render it as data. */
export interface SourceChip {
  provider: Provider
  title: string | null
  url: string | null
  external: true
  /** The account it came through ("Work", "Personal"), when the person has several. */
  account?: string | null
}

export interface IncomingWork {
  id: string
  title: string
  status: 'open' | 'done' | 'dropped'
  ownerId: string | null
  targetAt: string | null
  deadlineAt: string | null
  /** A response policy owns its deadline and owner. */
  fromPolicy: boolean
  /** When its next planned block starts, if it is planned. */
  plannedAt: string | null
}

/** One signal and what intake did with it. title, snippet, actorName and channel come from outside (external). */
export interface IncomingItem {
  id: string
  provider: Provider
  kind: SignalKind
  title: string
  snippet: string | null
  url: string | null
  actorName: string | null
  channel: string | null
  occurredAt: string
  receivedAt: string
  dueAt: string | null
  urgency: SignalUrgency
  resolvedInSource: boolean
  outcome: IntakeOutcome
  decidedBy: IntakeDecider
  /** One line: "Mention from Dana in #sales asking for the pricing deck; needs your reply; about 15 min". */
  reason: string | null
  effortMinutes: number | null
  minBlockMinutes: number | null
  context: string | null
  /** The work, when it is the person's own or an unassigned mission. */
  work: IncomingWork | null
  /** A policy gave the work to someone else. */
  assignedElsewhere: boolean
  sources: SourceChip[]
  /** Done in the source: offer "Mark done" (POST done) or "Keep open" (POST keep-open). */
  suggestDone: boolean
  feedback: IntakeFeedback
  external: true
}

export interface IncomingPage {
  items: IncomingItem[]
  page: number
  pageSize: number
  hasMore: boolean
}

export interface IntakeRule {
  id: string
  provider: Provider
  kind: SignalKind | null
  channel: string | null
  actor: string | null
  action: 'ignore' | 'later'
  description: string
  createdAt: string
}

/** dropped, deferred, created (wrong on an ignored item), policyOwned (the task stays) or recorded. */
export interface FeedbackResult {
  item: IncomingItem
  rule: IntakeRule | null
  effect: 'dropped' | 'deferred' | 'created' | 'policyOwned' | 'recorded'
}

export interface SourceCounts {
  received: number
  created: number
  linked: number
  ignored: number
  calendar: number
}

export interface SourceStatus {
  provider: Provider
  name: string
  scope: 'org' | 'user'
  needsConsent: boolean
  connected: boolean
  connectionId: string | null
  displayName: string | null
  status: 'active' | 'needsAttention' | 'disconnected' | null
  lastSyncAt: string | null
  error: string | null
  /** Today's signals for the person, by what intake did. */
  today: SourceCounts
  openTasks: number
  /** The person's own connections of it: a Google source may have several (work and personal). */
  accounts?: SourceAccount[] | null
  /** The connection shown is a sample source. */
  sample?: boolean
  /** The real one is connected and a sample one is still beside it: offer to remove the sample. */
  sampleConnectionId?: string | null
}

/**
 * One of the person's own connections of a source. Status needsAttention: sign in to it again; error "reconnect" means
 * Google ended the grant (revoked, or an External app in Testing after 7 days).
 */
export interface SourceAccount {
  connectionId: string
  /** The account: a Google connection's email. */
  displayName: string
  /** The person's own name for it: "Work", "Personal". */
  label: string | null
  /** What comes through it is the person's alone: others see only busy time. */
  private: boolean
  status: 'active' | 'needsAttention' | 'disconnected'
  lastSyncAt: string | null
  error: string | null
  today: SourceCounts
  /** A sample source ("Try with sample data"): its own connection beside any real account, labelled Sample. */
  sample?: boolean
}

/** A manager sees only whether each person connected each personal source. */
export interface PersonConnected {
  userId: string
  name: string
  connected: Record<Provider, boolean>
}

export interface SourcesStatus {
  sources: SourceStatus[]
  team: PersonConnected[]
}

export interface IncomingQuery {
  page?: number
  pageSize?: number
  provider?: Provider
  outcome?: IntakeOutcome
  since?: string
  /** Only what came in since the start of the person's day. */
  today?: boolean
}

export const incomingApi = {
  list: (q: IncomingQuery = {}) => request<IncomingPage>('GET', `/api/incoming${query({ ...q })}`),
  get: (id: string) => request<IncomingItem>('GET', `/api/incoming/${id}`),
  feedback: (id: string, kind: Exclude<IntakeFeedback, 'none'>, note?: string, scope?: IntakeRuleScope) =>
    request<FeedbackResult>('POST', `/api/incoming/${id}/feedback`, { kind, note, scope }),
  confirmDone: (id: string) => request<void>('POST', `/api/incoming/${id}/done`),
  keepOpen: (id: string) => request<void>('POST', `/api/incoming/${id}/keep-open`),
  rules: () => request<IntakeRule[]>('GET', '/api/intake/rules'),
  addRule: (signalId: string, action: IntakeRule['action'] = 'ignore', scope: IntakeRuleScope = 'auto') =>
    request<IntakeRule>('POST', '/api/intake/rules', { signalId, action, scope }),
  deleteRule: (id: string) => request<void>('DELETE', `/api/intake/rules/${id}`),
  taskSources: (taskId: string) => request<SourceChip[]>('GET', `/api/tasks/${taskId}/sources`),
  sourcesStatus: () => request<SourcesStatus>('GET', '/api/sources/status'),
}
