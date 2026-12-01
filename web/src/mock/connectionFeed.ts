import type { ConnectionFeed, FeedItem, FeedSkipped } from '../api/connectionFeed'
import { BRENDON, DANA } from './org'

/** The org's Fireflies connection, as Admin → Connector apps → Fireflies → What came in shows it. */
export const FIREFLIES_CONNECTION = '01a23295-aa8f-7801-8c6a-57af79e8ff01'

const MAYA = '01a22bdf-0000-7000-8000-00000000a1a1'
const AVI = '01a22bdf-0000-7000-8000-00000000a2a2'

let n = 0
const id = () => `01a23300-0000-7000-8000-${String(++n).padStart(12, '0')}`

function item(title: string, meeting: string, at: string, personId: string | null, landing: FeedItem['landing'], work: Partial<FeedItem['work']> | null, reason: string | null = null): FeedItem {
  return {
    id: id(), kind: 'actionItem', title, url: `https://app.fireflies.ai/view/${encodeURIComponent(meeting)}`, channel: meeting, actorName: 'Dana Levi',
    occurredAt: at, receivedAt: at, dueAt: null, outcome: landing === 'ignored' ? 'ignored' : 'created', decidedBy: 'rule', reason, personId, landing,
    work: work && { id: id(), title, status: 'open', awaitsAccept: landing === 'waiting', plannedAt: null, targetAt: null, deadlineAt: null, late: false, ...work },
    feedback: 'none', resolvedInSource: false, external: true,
  }
}

const skipped = (title: string, meeting: string, at: string, who: string): FeedSkipped => ({
  id: id(), title, channel: meeting, url: `https://app.fireflies.ai/view/${encodeURIComponent(meeting)}`, for: who, reason: 'No one in Kept by that name',
  occurredAt: at, seenAt: '2026-12-01T08:25:00Z', external: true,
})

const weekly = 'Routy + Blexr Weekly Catch-up'
const pricing = 'Pricing review: enterprise tier'
const standup = 'Commercial stand-up'

export const firefliesFeed: ConnectionFeed = {
  id: FIREFLIES_CONNECTION,
  provider: 'fireflies',
  displayName: 'Fireflies',
  lastSyncedAt: '2026-12-01T08:25:00Z',
  lastError: null,
  since: '2026-11-24T08:30:00Z',
  truncated: false,
  people: [
    { id: BRENDON, name: 'Brendon Spiteri', percent: 134, status: 'over' },
    { id: DANA, name: 'Dana Levi', percent: 88, status: 'inRange' },
    { id: MAYA, name: 'Maya Cohen', percent: 61, status: 'under' },
    { id: AVI, name: 'Avi Peretz', percent: null, status: 'unknown' },
  ],
  crm: null,
  items: [
    item('Check SSO pricing with the platform team', weekly, '2026-12-01T07:40:00Z', BRENDON, 'waiting',
      { plannedAt: '2026-12-08T12:00:00Z', deadlineAt: '2026-12-04T15:00:00Z', late: true }),
    item('Send Blexr the revised affiliate terms', weekly, '2026-12-01T07:40:00Z', BRENDON, 'waiting', { plannedAt: '2026-12-03T09:00:00Z' }),
    item('Review Routy tickets with Abby', weekly, '2026-12-01T07:40:00Z', MAYA, 'planned', { plannedAt: '2026-12-01T13:00:00Z' }),
    item('Book the venue for the January offsite', weekly, '2026-12-01T07:40:00Z', DANA, 'notPlaced', { plannedAt: null, targetAt: '2026-12-11T15:00:00Z' }),
    item('Draft the enterprise pricing page', pricing, '2026-11-30T14:10:00Z', MAYA, 'planned', { plannedAt: '2026-12-02T07:00:00Z', deadlineAt: '2026-12-04T15:00:00Z' }),
    item('Get legal to look at the MSA changes', pricing, '2026-11-30T14:10:00Z', BRENDON, 'waiting',
      { plannedAt: '2026-12-10T08:00:00Z', targetAt: '2026-12-07T15:00:00Z', late: true }),
    item('Share the discount matrix', pricing, '2026-11-30T14:10:00Z', DANA, 'done', { status: 'done' }),
    item('Follow up with Avi on the SMS deals', standup, '2026-11-27T07:15:00Z', AVI, 'dropped', { status: 'dropped' }, 'Avi said not relevant'),
    item('Update the forecast sheet', standup, '2026-11-27T07:15:00Z', DANA, 'ignored', null, 'Ignored: things like this from “Commercial stand-up” (your rule)'),
  ],
  skipped: [
    skipped('Complete internal fixes', weekly, '2026-12-01T07:40:00Z', 'Blexr Team'),
    skipped('Replace the affiliate links on the review pages', weekly, '2026-12-01T07:40:00Z', 'Dave Long'),
    skipped('Send the signed order form', pricing, '2026-11-30T14:10:00Z', 'Acme Partners'),
  ],
}
