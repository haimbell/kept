import { query, request } from './http'
import type { IntakeDecider, IntakeFeedback, IntakeOutcome, SignalKind } from './incoming'

/** Where an item landed, in one word: the feed's filter and the row's chip. */
export type FeedLanding = 'pending' | 'planned' | 'waiting' | 'notPlaced' | 'done' | 'dropped' | 'ignored' | 'calendar'

export type LoadStatus = 'unknown' | 'under' | 'inRange' | 'over'

/** The task an item became or joined. */
export interface FeedWork {
  id: string
  title: string
  status: 'open' | 'done' | 'dropped'
  awaitsAccept: boolean
  /** When its next block (planned, or held while it waits for Accept) starts; null when it has none ahead. */
  plannedAt: string | null
  targetAt: string | null
  deadlineAt: string | null
  /** Planned after its deadline (or target, with no deadline). */
  late: boolean
}

/** One item the connection brought in. title, channel and actorName come from outside (external): render as text. */
export interface FeedItem {
  id: string
  kind: SignalKind
  title: string
  url: string | null
  /** Where it was found: a meeting's title, a mailbox, a CRM list. */
  channel: string | null
  actorName: string | null
  occurredAt: string
  receivedAt: string
  dueAt: string | null
  outcome: IntakeOutcome
  decidedBy: IntakeDecider
  reason: string | null
  /** Who it went to; null for a team item nobody owns yet. */
  personId: string | null
  landing: FeedLanding
  work: FeedWork | null
  feedback: IntakeFeedback
  resolvedInSource: boolean
  external: true
}

/** An item the connection read and gave to no one (a client, a group). title, channel and for are outside text. */
export interface FeedSkipped {
  id: string
  title: string
  channel: string | null
  url: string | null
  /** Who the source said it was for ("Quillon Team"). */
  for: string | null
  reason: string
  occurredAt: string
  seenAt: string
  external: true
}

/** Someone items went to, with their load this week. */
export interface FeedPerson {
  id: string
  name: string
  percent: number | null
  status: LoadStatus
}

export interface CrmFeed {
  companies: number
  people: number
  untiered: number
  withoutOwner: number
  owners: { userId: string; name: string; companies: number; people: number }[]
  syncedAt: string | null
}

export interface ConnectionFeed {
  id: string
  provider: string
  displayName: string
  lastSyncedAt: string | null
  lastError: string | null
  since: string
  items: FeedItem[]
  /** More came in than the feed lists (the newest 500 are shown). */
  truncated: boolean
  skipped: FeedSkipped[]
  people: FeedPerson[]
  /** The CRM's client sync (Twenty). */
  crm: CrmFeed | null
}

export const connectionFeedApi = {
  /** Admins, org connections: what came in over the last `days` and where it landed. */
  get: (id: string, days?: number) => request<ConnectionFeed>('GET', `/api/connections/${id}/feed${query({ days })}`),
}
