import { describe, expect, it } from 'vitest'
import type { CurrentUser } from '../api/auth'
import { adminSettings, mySettings, nextMenuIndex, settingsSections } from './settingsMenu'

const user = (roles: string[]): CurrentUser => ({
  id: 'u', displayName: 'Maya Cohen', email: 'maya@halden.example', language: 'en', timeZone: 'Asia/Jerusalem', roles,
  org: { id: 'o', name: 'Halden', mode: 'organisation' }, jobRole: 'Support', teams: [{ id: 't', name: 'Support', isManager: false }],
  setup: { step: null, template: null, completedAt: '2026-11-01T00:00:00Z' }, mustChangePassword: false,
})

describe('settingsSections', () => {
  it('gives everyone My settings: hours, constants, connections, chatbot, notifications, language', () => {
    expect(mySettings.map((s) => s.name)).toEqual(['settings-hours', 'settings-constants', 'settings-connections', 'settings-chatbot', 'settings-notifications', 'settings-language'])
    expect(settingsSections(user(['member'])).mine).toBe(mySettings)
  })

  it('adds Admin (people, policies, clients, connector apps, AI and spend, teams and targets, company week, public holidays, reminders) for admins only', () => {
    expect(settingsSections(user(['member'])).admin).toEqual([])
    expect(settingsSections(user(['manager'])).admin).toEqual([])
    expect(settingsSections(user(['admin'])).admin.map((s) => s.name)).toEqual(['settings-people', 'settings-policies', 'settings-clients', 'settings-connector-apps', 'settings-ai-spend', 'settings-targets', 'settings-week', 'settings-holidays', 'settings-reminders'])
    expect(settingsSections(null)).toEqual({ mine: mySettings, admin: [] })
    expect(adminSettings).toHaveLength(9)
  })
})

describe('nextMenuIndex', () => {
  it('moves down and up, wrapping at either end', () => {
    expect(nextMenuIndex('ArrowDown', 0, 3)).toBe(1)
    expect(nextMenuIndex('ArrowDown', 2, 3)).toBe(0)
    expect(nextMenuIndex('ArrowUp', 0, 3)).toBe(2)
    expect(nextMenuIndex('ArrowUp', 2, 3)).toBe(1)
  })

  it('starts from the first or last item when none has focus, and jumps with Home and End', () => {
    expect(nextMenuIndex('ArrowDown', -1, 3)).toBe(0)
    expect(nextMenuIndex('ArrowUp', -1, 3)).toBe(2)
    expect(nextMenuIndex('Home', 2, 3)).toBe(0)
    expect(nextMenuIndex('End', 0, 3)).toBe(2)
  })

  it('ignores other keys and empty menus', () => {
    expect(nextMenuIndex('a', 0, 3)).toBeNull()
    expect(nextMenuIndex('ArrowDown', 0, 0)).toBeNull()
  })
})
