import { request } from './http'
import type { ShippedLevel } from './reminders'

/** My settings → Notifications: the per-type switches, where they go, this person's devices, the key browsers
 * subscribe with, and their own reminder level (read-only). */

/** Push to devices, a Slack DM from the Kept bot, or both. */
export type NotificationChannel = 'push' | 'slack' | 'both'

export interface NotificationSettings {
  actNow: boolean
  needsYou: boolean
  morning: boolean
  /** Questions about the person's own planned blocks: starting now? done? running over? */
  checkIns: boolean
  channel: NotificationChannel
}

/**
 * Whether Slack DMs can reach this person. bot: an admin added the Kept bot. connected: they connected their Slack.
 * interactive: Kept is on a public https address with the signing secret, so Slack can deliver button clicks.
 */
export interface SlackDelivery {
  bot: boolean
  connected: boolean
  interactive: boolean
  publicUrl: string | null
}

export interface PushDevice {
  id: string
  label: string
  endpoint: string
  createdAt: string
  lastSuccessAt: string | null
  lastFailureAt: string | null
  failures: number
}

/**
 * The person's own reminder level for tasks someone gives them, read-only: their manager (or an admin) sets it.
 * Only what it does; nothing of what the manager tracks on Team.
 */
export interface MyReminderLevel {
  /** A level Kept shipped: its name is translated while name is null. */
  key: ShippedLevel | null
  name: string | null
  intervalMinutes: number
  atBlockEnd: boolean
  bySlack: boolean
}

export interface NotificationsInfo {
  /** The install's VAPID public key, base64url. */
  publicKey: string
  settings: NotificationSettings
  devices: PushDevice[]
  slack: SlackDelivery
  reminders: MyReminderLevel
}

export interface DeviceInput {
  endpoint: string
  p256dh: string
  auth: string
  label: string
}

export const notificationsApi = {
  get: () => request<NotificationsInfo>('GET', '/api/notifications'),
  saveSettings: (settings: NotificationSettings) => request<NotificationSettings>('PUT', '/api/notifications/settings', settings),
  addDevice: (device: DeviceInput) => request<PushDevice>('POST', '/api/notifications/devices', device),
  removeDevice: (id: string) => request<void>('DELETE', `/api/notifications/devices/${id}`),
  test: () => request<{ delivered: number; failed: number; removed: number }>('POST', '/api/notifications/test'),
}
