import type { CurrentUser } from '../api/auth'
import { isAdmin } from '../api/auth'

/** One settings screen: its route name and its label key (settings.*). */
export interface SettingsEntry {
  name: string
  label: string
}

/** "My settings": what everyone sets for themselves. The profile menu and the settings tab row both read this. */
export const mySettings: SettingsEntry[] = [
  { name: 'settings-hours', label: 'settings.hours' },
  { name: 'settings-constants', label: 'settings.constants' },
  { name: 'settings-connections', label: 'settings.connections' },
  { name: 'settings-chatbot', label: 'settings.chatbot' },
  { name: 'settings-notifications', label: 'settings.notifications' },
  { name: 'settings-language', label: 'settings.language' },
]

/** "Admin": the organisation's settings, for admins only. */
export const adminSettings: SettingsEntry[] = [
  { name: 'settings-people', label: 'settings.people' },
  { name: 'settings-policies', label: 'settings.policies' },
  { name: 'settings-clients', label: 'settings.clients' },
  { name: 'settings-connector-apps', label: 'settings.connectorApps' },
  { name: 'settings-ai-spend', label: 'settings.aiSpend' },
  { name: 'settings-targets', label: 'settings.targets' },
  { name: 'settings-week', label: 'settings.companyWeek' },
  { name: 'settings-holidays', label: 'settings.holidays' },
  { name: 'settings-reminders', label: 'settings.reminders' },
]

/** The profile menu's sections for this person: My settings always, Admin only for admins. */
export function settingsSections(user: CurrentUser | null): { mine: SettingsEntry[]; admin: SettingsEntry[] } {
  return { mine: mySettings, admin: isAdmin(user) ? adminSettings : [] }
}

/** Which menu item the keyboard lands on next: arrows wrap around, Home and End jump; null for any other key. */
export function nextMenuIndex(key: string, current: number, count: number): number | null {
  if (count === 0) return null
  switch (key) {
    case 'ArrowDown': return current < 0 ? 0 : (current + 1) % count
    case 'ArrowUp': return current < 0 ? count - 1 : (current - 1 + count) % count
    case 'Home': return 0
    case 'End': return count - 1
    default: return null
  }
}
