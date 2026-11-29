import { request } from './http'

/** My settings → Notifications: the per-type switches, this person's devices and the key browsers subscribe with. */

export interface NotificationSettings {
  actNow: boolean
  needsYou: boolean
  morning: boolean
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

export interface NotificationsInfo {
  /** The install's VAPID public key, base64url. */
  publicKey: string
  settings: NotificationSettings
  devices: PushDevice[]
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
