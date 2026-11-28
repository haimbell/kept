import type { IncomingItem, SourceStatus } from '../api/incoming'
import type { ProviderInfo } from '../api/sources'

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
