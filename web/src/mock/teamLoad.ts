import type { DayLoad, MemberLoad, TeamLoad } from '../api/team'
import type { TeamWaiting } from '../api/reminders'
import { BRENDON, DANA } from './org'
import { people, teams } from './people'

/**
 * The Team screen (GET /api/teams/{id or all}/load) for Dana, an admin: one of Halden's teams, or Everyone — the whole
 * org once each, with the teams each person is on, Omer on none.
 */
const WEEK = ['2026-11-30', '2026-12-01', '2026-12-02', '2026-12-03', '2026-12-04']
const loadOf: Record<string, number[]> = {
  [DANA]: [70, 85, 60, 40, 30],
  [BRENDON]: [95, 110, 80, 0, 60],
  'p-maya': [60, 70, 75, 55, 40],
  'p-tom': [40, 50, 30, 60, 20],
  'p-noa': [80, 90, 85, 70, 50],
  'p-sam': [55, 65, 70, 60, 45],
  'p-lior': [20, 30, 25, 10, 0],
  'p-eli': [45, 50, 40, 35, 30],
  'p-omer': [10, 15, 0, 5, 0],
}

function member(id: string, everyone: boolean): MemberLoad {
  const p = people.find((x) => x.id === id)!
  const percents = loadOf[id] ?? WEEK.map(() => 50)
  const days: DayLoad[] = WEEK.map((date, i) => ({ date, percent: percents[i]!, workMinutes: Math.round(percents[i]! * 4.8), availableMinutes: 480, off: false }))
  const percent = Math.round(percents.reduce((a, b) => a + b, 0) / percents.length)
  const status = percent > 85 ? 'over' : percent < 40 ? 'under' : 'inRange'
  return {
    userId: p.id, name: p.name, jobRole: p.jobRole, partTime: false,
    load: { percent, workMinutes: percent * 24, availableMinutes: 2400, constantMinutes: 120, range: { minPercent: 40, maxPercent: 85, from: 'organisation', fromLabel: 'Halden Group', until: null }, status, weeks: 1, flagged: false },
    days, pastWindow: id === BRENDON ? 1 : 0, silentSlips: 0, connected: { mailbox: p.lastActiveAt !== null, calendar: p.lastActiveAt !== null },
    push: p.lastActiveAt ? 'reachable' : 'noDevice',
    teams: everyone ? teams.filter((t) => t.members.some((m) => m.id === id)).map((t) => t.name).sort() : null,
  }
}

export function teamLoad(scope: string): TeamLoad | null {
  const team = teams.find((t) => t.id === scope)
  if (!team && scope !== 'all') return null
  const onATeam = teams.some((t) => t.members.some((m) => m.id === DANA))
  const ids = team ? team.members.map((m) => m.id) : people.map((p) => p.id).filter((id) => id !== DANA || onATeam)
  return {
    team: team ? { id: team.id, name: team.name } : null,
    teams: teams.map((t) => ({ id: t.id, name: t.name })),
    weekStart: WEEK[0]!, days: WEEK,
    members: [...ids].sort((a, b) => people.find((p) => p.id === a)!.name.localeCompare(people.find((p) => p.id === b)!.name)).map((id) => member(id, !team)),
    stats: { unassignedThisWeek: 2, unassignedLastWeek: 3, movedPastWindow: 1, silentSlips: 0, clientEmails: null },
    moved: [], unassigned: [],
  }
}

export const teamWaiting: TeamWaiting = { people: [], cantByThen: [], levels: [] }
