import type { IncomingItem, SourceStatus } from '../api/incoming'
import type { CalendarEventView } from '../api/plan'
import type { ProviderInfo } from '../api/sources'
import type { CalendarItem } from '../lib/planCalendar'

export const l = (en: string) => ({ en, he: `${en} (he)` })

export function provider(over: Partial<ProviderInfo> = {}): ProviderInfo {
  return {
    provider: 'gmail',
    name: l('Gmail'),
    icon: 'email',
    scope: 'user',
    needsConsent: true,
    summary: l('Read-only · client threads only'),
    reads: [l('Sender, subject and time of threads from clients')],
    never: [l('Store message bodies')],
    facts: [{ label: l('Access'), value: l('Read-only') }],
    connect: { path: '/api/connections/google/start', body: { product: 'gmail' } },
    app: 'google',
    appConfigured: true,
    ...over,
  }
}

export function status(over: Partial<SourceStatus> = {}): SourceStatus {
  return {
    provider: 'gmail',
    name: 'Gmail',
    scope: 'user',
    needsConsent: true,
    connected: true,
    connectionId: 'c-1',
    displayName: 'maya@halden.example',
    status: 'active',
    lastSyncAt: '2026-12-03T08:36:00Z',
    error: null,
    today: { received: 4, created: 1, linked: 2, ignored: 1, calendar: 0 },
    openTasks: 3,
    ...over,
  }
}

export function item(over: Partial<IncomingItem> = {}): IncomingItem {
  return {
    id: 'i-1',
    provider: 'gmail',
    kind: 'messageAwaitingReply',
    title: 'Seat count before the renewal',
    snippet: null,
    url: 'https://mail.google.com/mail/u/0/#inbox/x',
    actorName: 'Adèle Martin',
    channel: null,
    occurredAt: '2026-12-03T07:50:00Z',
    receivedAt: '2026-12-03T07:51:00Z',
    dueAt: null,
    urgency: 'normal',
    resolvedInSource: false,
    outcome: 'created',
    decidedBy: 'ai',
    reason: 'Adèle needs the final seat count before Friday',
    effortMinutes: 15,
    minBlockMinutes: 15,
    context: null,
    work: { id: 'w-1', title: 'Confirm the seat count with Adèle', status: 'open', ownerId: 'u-1', targetAt: null, deadlineAt: null, fromPolicy: false, plannedAt: '2026-12-03T09:30:00Z' },
    assignedElsewhere: false,
    sources: [],
    suggestDone: false,
    feedback: 'none',
    external: true,
    ...over,
  }
}

// ---- Day calendar items (lib/planCalendar) ----

/** 30 November 2026, UTC. */
export const dayAt = (hm: string) => `2026-11-30T${hm}:00Z`

export function constantItem(over: { name?: string | null; setByManager?: boolean; start?: string; end?: string } = {}): CalendarItem {
  const start = over.start ?? dayAt('12:30')
  const end = over.end ?? dayAt('13:15')
  const name = over.name === undefined ? 'Lunch' : over.name
  return {
    key: `c:k1:${start}`, variant: 'constant', start, end,
    source: { type: 'constant', constant: { id: 'k1', name, start, end, minutes: 45, fullRoom: true, setByManager: over.setByManager ?? false } },
  }
}

export function freeItem(start = dayAt('13:45'), end = dayAt('15:00')): CalendarItem {
  return { key: `f:${start}`, variant: 'free', start, end, source: { type: 'free', span: { start, end } } }
}

export function blockItem(over: { id?: string; title?: string; start?: string; end?: string; pinned?: boolean; partCount?: number } = {}): CalendarItem {
  const start = over.start ?? dayAt('10:00')
  const end = over.end ?? dayAt('11:00')
  const id = over.id ?? 'b1'
  return {
    key: `b:${id}:${start}`, variant: 'focus', start, end,
    source: {
      type: 'block',
      block: {
        id, start, end, blockType: 'focus', pinned: over.pinned ?? false, part: 1, partCount: over.partCount ?? 1, recurring: null,
        task: { id: 't1', title: over.title ?? 'Write the report', timeClass: 'flexible', horizon: 'thisWeek', rank: 50, tags: [], sources: [], targetAt: null, deadlineAt: null, context: null, effortSeconds: 3600, goalId: null },
      },
    },
  }
}

export function meetingItem(url: string | null = 'https://calendar.example/e1'): CalendarItem {
  const start = dayAt('14:00')
  const end = dayAt('15:00')
  return {
    key: 'e:e1', variant: 'internal', start, end,
    source: { type: 'event', event: { id: 'e1', title: 'Team sync', start, end, allDay: false, kind: 'meeting', fixed: true, audience: 'internal', lateness: 'lateIsOk', url, blocksOverride: null } },
  }
}

/** An all-day event on 30 November 2026: out of office ('leave') unless kind says otherwise. */
export function allDayEvent(over: Partial<CalendarEventView> = {}): CalendarEventView {
  return {
    id: 'a1', title: 'Out of office', start: '2026-11-30T00:00:00Z', end: '2026-12-01T00:00:00Z', allDay: true, kind: 'leave', fixed: true,
    audience: 'none', lateness: 'lateIsOk', url: null, blocksOverride: null, ...over,
  }
}
