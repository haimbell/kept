import { ApiError } from '../api/http'
import type { SourceStatus } from '../api/incoming'
import type { ProviderInfo, TwentyTasks, TwentyWebhook } from '../api/sources'

/** What a source's card or strip item shows: one of four states, each with its chip. */
export type ConnectionState = 'connected' | 'error' | 'needsAttention' | 'notConnected'

export function connectionState(status: Pick<SourceStatus, 'connected' | 'status' | 'error'> | null | undefined): ConnectionState {
  if (!status?.connected) return 'notConnected'
  if (status.status === 'needsAttention') return 'needsAttention'
  if (status.error) return 'error'
  return 'connected'
}

/** The chip's style class (design: .chip.ok, .chip.warn, plain) and its label key under connections.state. */
export function stateChip(state: ConnectionState): { cls: string; key: string } {
  switch (state) {
    case 'connected': return { cls: 'ok', key: 'connections.state.connected' }
    case 'error': return { cls: 'err', key: 'connections.state.error' }
    case 'needsAttention': return { cls: 'warn', key: 'connections.state.needsAttention' }
    default: return { cls: '', key: 'connections.state.notConnected' }
  }
}

/** What the person can do next with a source they don't have yet. */
export type ConnectAction = 'consent' | 'connect' | 'unavailable' | 'none'

export function connectAction(info: Pick<ProviderInfo, 'connect' | 'needsConsent' | 'appConfigured'>): ConnectAction {
  if (!info.connect) return 'none'
  if (info.appConfigured === false) return 'unavailable'
  return info.needsConsent ? 'consent' : 'connect'
}

export interface SourceRow {
  info: ProviderInfo
  status: SourceStatus | null
  state: ConnectionState
}

/** The catalog joined with the person's status, for one scope, in the catalog's order. */
export function sourceRows(providers: ProviderInfo[], statuses: SourceStatus[], scope: 'user' | 'org'): SourceRow[] {
  return providers
    .filter((p) => p.scope === scope)
    .map((info) => {
      const status = statuses.find((s) => s.provider === info.provider) ?? null
      return { info, status, state: connectionState(status) }
    })
}

/** "4 min ago", "yesterday": a past instant relative to now, in the UI language. */
export function ago(instant: string, now: Date, locale: string): string {
  const seconds = Math.round((Date.parse(instant) - now.getTime()) / 1000)
  const rtf = new Intl.RelativeTimeFormat(locale, { numeric: 'auto', style: 'short' })
  const abs = Math.abs(seconds)
  if (abs < 60) return rtf.format(0, 'minute')
  if (abs < 3600) return rtf.format(Math.round(seconds / 60), 'minute')
  if (abs < 86400) return rtf.format(Math.round(seconds / 3600), 'hour')
  return rtf.format(Math.round(seconds / 86400), 'day')
}

/**
 * The sources Today shows: the person's own connected ones, and org sources (CRM, webhooks) that sent them something
 * today. None means Today shows the one-time "connect your tools" hint instead.
 */
export function visibleSources<T extends Pick<SourceStatus, 'scope' | 'connected' | 'today'>>(sources: T[]): T[] {
  return sources.filter((s) => (s.scope === 'user' ? s.connected : s.connected && s.today.received > 0))
}

/**
 * The Twenty connection's tasks line, as a message key and its values: "Tasks: on · 12 open, 9 for people in Kept",
 * "Tasks: on · read on the next sync", "Tasks: off", or the read's error.
 */
export function twentyTasksLine(tasks: TwentyTasks | null | undefined): { key: string; values: Record<string, string | number> } {
  if (!tasks?.enabled) return { key: 'connections.tasksOff', values: {} }
  if (tasks.error) return { key: 'connections.tasksError', values: { error: tasks.error } }
  if (tasks.open == null) return { key: 'connections.tasksPending', values: {} }
  return { key: 'connections.tasksFound', values: { open: tasks.open, assigned: tasks.assigned ?? 0 } }
}

/** Twenty's webhook line: live (and when it last heard), waiting for its first change, or to be added by hand. */
export function twentyWebhookLine(hook: TwentyWebhook | null | undefined): { key: string; live: boolean } {
  if (!hook) return { key: 'connections.twentyHook.unknown', live: false }
  if (!hook.registered && !hook.lastEventAt) return { key: 'connections.twentyHook.manual', live: false }
  return { key: hook.lastEventAt ? 'connections.twentyHook.live' : 'connections.twentyHook.waiting', live: true }
}

/**
 * The message key for a connection action that failed. A 409 says why: "busy" is a sync already running (not a
 * failure); any other 409 means the source isn't set up on this Kept.
 */
export function actionFailure(e: unknown): { key: string; bad: boolean } {
  if (!(e instanceof ApiError) || e.status !== 409) return { key: 'connections.failed', bad: true }
  return (e.body as { error?: string } | undefined)?.error === 'busy' ? { key: 'connections.busy', bad: false } : { key: 'connections.notSetUp', bad: true }
}
