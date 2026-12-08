import type { InviteInfo } from '../api/auth'
import type { Invite, Person, Team } from '../api/team'
import { BRENDON, DANA, MOCK_NOW } from './org'

/**
 * Halden Group's people and teams for People and teams (Settings → Admin): most signed in, a few still invited.
 * Inviting an address at no-smtp.example plays an install without SMTP: the invite comes back with its link to copy.
 */
const ago = (minutes: number) => new Date(Date.parse(MOCK_NOW) - minutes * 60_000).toISOString()
const COMMERCIAL = 'team-commercial'
const SUPPORT = 'team-support'
const FINANCE = 'team-finance'

/** Where they work from: Malta by time zone unless set (country), or null when the time zone doesn't say. */
const zones: Record<string, string> = { MT: 'Europe/Malta', IL: 'Asia/Jerusalem', PH: 'Asia/Manila', UA: 'Europe/Kyiv', US: 'America/New_York' }
const person = (id: string, name: string, jobRole: string | null, access: Person['access'], teamIds: string[], lastActiveAt: string | null,
  country: string | null = null, countryInUse: string | null = country ?? 'MT', timeZone = zones[countryInUse ?? ''] ?? 'UTC'): Person =>
  ({ id, name, email: `${name.split(' ')[0]!.toLowerCase()}@halden.example`, jobRole, access, teamIds, lastActiveAt, country, countryInUse, timeZone })

export const people: Person[] = [
  person(DANA, 'Dana Levi', 'Sales manager', 'admin', [COMMERCIAL], ago(2), null, 'IL'),
  person(BRENDON, 'Brendon Shaw', 'Account owner', 'member', [COMMERCIAL], ago(14)),
  person('p-maya', 'Maya Cohen', 'Account owner', 'member', [COMMERCIAL], ago(60 * 3)),
  person('p-tom', 'Tom Bar', 'Account owner', 'member', [COMMERCIAL, SUPPORT], ago(60 * 26)),
  person('p-noa', 'Noa Peretz', 'Support lead', 'manager', [SUPPORT], ago(45), null, 'PH'),
  person('p-sam', 'Sam Ortiz', 'Support agent', 'member', [SUPPORT], ago(60 * 5), 'PH', 'PH', 'Asia/Jerusalem'),
  person('p-lior', 'Lior Ben-David', 'Support agent', 'member', [SUPPORT], null, 'UA'),
  person('p-eli', 'Eli Friedman', 'Controller', 'manager', [FINANCE], ago(60 * 24 * 3), null, 'US'),
  person('p-omer', 'Omer Katz', null, 'member', [], null, null, null),
]

const ref = (id: string) => {
  const p = people.find((x) => x.id === id)!
  return { id: p.id, name: p.name, jobRole: p.jobRole }
}
export const teams: Team[] = [
  { id: COMMERCIAL, name: 'Commercial', managerId: DANA, managerName: 'Dana Levi', members: [DANA, BRENDON, 'p-maya', 'p-tom'].map(ref) },
  { id: SUPPORT, name: 'Support', managerId: 'p-noa', managerName: 'Noa Peretz', members: ['p-noa', 'p-sam', 'p-lior', 'p-tom'].map(ref) },
  { id: FINANCE, name: 'Finance', managerId: 'p-eli', managerName: 'Eli Friedman', members: ['p-eli'].map(ref) },
]

const TOKEN = 'mock-invite-token'
export const invite = (userId: string, email: string): Invite => ({
  emailed: !email.endsWith('@no-smtp.example'),
  problem: email.endsWith('@no-smtp.example') ? 'not-configured' : null,
  link: `https://kept.halden.example/welcome?user=${userId}&token=${TOKEN}`,
  expiresAt: new Date(Date.parse(MOCK_NOW) + 7 * 86_400_000).toISOString(),
})

/** The welcome page for Lior's invite; any other token is a used or out-of-date link. */
export const inviteInfo = (token: string | null): InviteInfo | null =>
  token === TOKEN ? { name: 'Lior Ben-David', email: 'lior@halden.example', org: 'Halden Group', sso: null } : null
