import type { CurrentUser } from '../api/auth'

/** The mock's clock: Tuesday 1 December 2026, 10:30 in Brendon's zone. The browser clock is pinned to it too. */
export const MOCK_NOW = '2026-12-01T08:30:00Z'
export const ZONE = 'Asia/Jerusalem'
export const OFFSET = '+02:00'

export const DANA = '00000000-0000-4000-8000-00000000da0a'
export const BRENDON = '01a22bdf-8b17-7125-aa73-1f409ab6f07a'

/** Signed in already: Dana Levi, admin and manager of the Commercial team. No login in mock mode. */
export const me: CurrentUser = {
  id: DANA,
  displayName: 'Dana Levi',
  email: 'dana@halden.example',
  language: 'en',
  timeZone: ZONE,
  roles: ['admin', 'manager', 'member'],
  org: { id: 'org-halden', name: 'Halden Group', mode: 'organisation' },
  jobRole: 'Sales manager',
  teams: [{ id: 'team-commercial', name: 'Commercial', isManager: true }],
  setup: { step: null, template: null, completedAt: '2026-11-20T09:00:00Z' },
  mustChangePassword: false,
}
