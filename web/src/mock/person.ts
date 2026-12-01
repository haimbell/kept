import type { ManagerDay, ManagerItem, PersonHistory, PersonTask, PersonTimeOff, PersonToday, PersonWeek, Weekday } from '../api/team'
import { MOCK_NOW, ZONE, OFFSET, BRENDON, DANA } from './org'

/**
 * Brendon Spiteri's week as Dana (admin and his manager) sees it, shaped like the real beta data that showed the bugs:
 * a Monday packed with 15-minute "Follow up on new lead" tasks, a few long ones, a meeting, half a day off on Thursday.
 */

const WEEK_START = '2026-11-30'
const at = (date: string, hhmm: string) => new Date(`${date}T${hhmm}:00${OFFSET}`).toISOString()
const addDays = (date: string, n: number) => {
  const d = new Date(`${date}T00:00:00Z`)
  d.setUTCDate(d.getUTCDate() + n)
  return d.toISOString().slice(0, 10)
}

type Planned = { kind: 'task' | 'busy' | 'off'; from: string; to: string; title?: string; fromYou?: boolean }
const leads = ['Lumen Labs', 'Ostra Foods', 'Vela Studio', 'Cipher Ads', 'Netrefer', 'Blexr', 'Halden & Co', 'Brightpath', 'TrafficKnights', 'Northwind', 'Acme', 'Globex']
const followUps = (date: string, from: string, n: number): Planned[] =>
  Array.from({ length: n }, (_, i) => {
    const start = new Date(at(date, from)).getTime() + i * 15 * 60_000
    const iso = (ms: number) => new Date(ms).toISOString().slice(11, 16)
    const local = (ms: number) => iso(ms + 2 * 3600_000)
    return { kind: 'task', from: local(start), to: local(start + 15 * 60_000), title: `Follow up on new lead · ${leads[i % leads.length]}` }
  })

// Local times (UTC+2). Work Brendon took on himself or got from the CRM/email; fromYou marks what Dana gave.
const plan: Record<string, Planned[]> = {
  '2026-11-30': [
    { kind: 'busy', from: '09:00', to: '10:00' },
    ...followUps('2026-11-30', '10:00', 14),
    { kind: 'task', from: '13:30', to: '15:00', title: 'Find more SMS deals in the UK', fromYou: true },
    { kind: 'task', from: '15:00', to: '16:00', title: 'Resume promoting previously created content' },
    { kind: 'task', from: '16:00', to: '17:00', title: 'Catch-up call with Blexr' },
  ],
  '2026-12-01': [
    ...followUps('2026-12-01', '09:00', 6),
    { kind: 'task', from: '10:30', to: '10:45', title: 'Schedule calls with the new affiliates' },
    { kind: 'task', from: '10:45', to: '12:00', title: 'Onboard TrafficKnights brands onto the platform', fromYou: true },
    { kind: 'busy', from: '12:00', to: '13:00' },
    { kind: 'task', from: '13:00', to: '15:00', title: 'Find more SMS deals in the UK', fromYou: true },
    { kind: 'task', from: '15:00', to: '15:45', title: 'Explore new content ideas and marketing opportunities' },
  ],
  '2026-12-02': [
    { kind: 'task', from: '09:00', to: '10:00', title: 'Continue supporting 96 Leads' },
    { kind: 'task', from: '10:00', to: '10:10', title: 'Reach out to Cipher Ads' },
    { kind: 'task', from: '10:10', to: '10:40', title: 'Netrefer catch-up' },
    { kind: 'task', from: '10:40', to: '11:10', title: 'Discuss SMS traffic with Ostra', fromYou: true },
    { kind: 'task', from: '11:10', to: '11:40', title: 'Discuss the new tracking links' },
  ],
  '2026-12-03': [{ kind: 'off', from: '13:00', to: '17:00' }],
  '2026-12-06': [],
}

const working: Weekday[] = ['sunday', 'monday', 'tuesday', 'wednesday', 'thursday']
const dayNames: Weekday[] = ['sunday', 'monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday']

let ids = 0
const taskIds = new Map<string, string>()
const taskId = (title: string) => {
  if (!taskIds.has(title)) taskIds.set(title, `00000000-0000-4000-8000-${String(++ids).padStart(12, '0')}`)
  return taskIds.get(title)!
}

function day(date: string): ManagerDay {
  const weekday = dayNames[new Date(`${date}T00:00:00Z`).getUTCDay()]!
  const works = working.includes(weekday)
  const hours = works ? [{ start: at(date, '09:00'), end: at(date, '17:00') }] : []
  const planned = plan[date] ?? []
  const items: ManagerItem[] = planned.map((p) => ({
    kind: p.kind,
    start: at(date, p.from),
    end: at(date, p.to),
    title: p.kind === 'task' ? p.title! : null,
    taskId: p.kind === 'task' ? taskId(p.title!) : null,
    fromYou: !!p.fromYou,
  }))
  // Free: working time nothing covers, in stretches of 15 minutes or more.
  if (works) {
    const taken = [...items].sort((a, b) => a.start.localeCompare(b.start))
    let cursor = at(date, '09:00')
    for (const i of [...taken, { start: at(date, '17:00'), end: at(date, '17:00') }]) {
      if (new Date(i.start).getTime() - new Date(cursor).getTime() >= 15 * 60_000)
        items.push({ kind: 'free', start: cursor, end: i.start, title: null, taskId: null, fromYou: false })
      if (i.end > cursor) cursor = i.end
    }
  }
  items.sort((a, b) => a.start.localeCompare(b.start))
  const workMinutes = planned.filter((p) => p.kind !== 'off').reduce((m, p) => m + (new Date(at(date, p.to)).getTime() - new Date(at(date, p.from)).getTime()) / 60_000, 0)
  const available = works ? 480 - planned.filter((p) => p.kind === 'off').reduce((m, p) => m + (new Date(at(date, p.to)).getTime() - new Date(at(date, p.from)).getTime()) / 60_000, 0) : 0
  return {
    date,
    dayStart: at(date, '00:00'),
    dayEnd: at(addDays(date, 1), '00:00'),
    workingHours: hours,
    items,
    constants: date === '2026-12-01' ? [{ name: 'Lunch', minutes: 30, setByManager: false }] : [],
    load: { date, percent: available ? Math.round((workMinutes / available) * 100) : null, workMinutes, availableMinutes: available, off: !works },
  }
}

export const week: PersonWeek = {
  person: {
    id: BRENDON,
    name: 'Brendon Spiteri',
    jobRole: 'Head of Commercial',
    workingHours: working.slice(1).concat('sunday').map((d) => ({ day: d, start: '09:00:00', end: '17:00:00' })),
    connected: { mailbox: false, calendar: false },
    teams: [{ id: 'team-commercial', name: 'Commercial' }],
  },
  weekStart: WEEK_START,
  timeZone: ZONE,
  days: Array.from({ length: 7 }, (_, i) => day(addDays(WEEK_START, i))),
  knownRoomMinutes: 30,
  load: {
    percent: 61, workMinutes: 1170, availableMinutes: 1920, constantMinutes: 30, status: 'under', weeks: 1, flagged: false,
    range: { minPercent: 70, maxPercent: 85, from: 'role', fromLabel: 'Commercial', until: null },
  },
}

export const today: PersonToday = {
  id: BRENDON,
  name: 'Brendon Spiteri',
  timeZone: ZONE,
  lastActiveAt: new Date(new Date(MOCK_NOW).getTime() - 42 * 60_000).toISOString(),
  apps: [
    { kind: 'source', provider: 'gmail', name: { en: 'Gmail', he: 'Gmail' }, icon: 'gmail', connectedAt: '2026-11-20T09:00:00Z', lastSyncAt: '2026-12-01T08:25:00Z', health: 'ok', sample: false },
    { kind: 'source', provider: 'twenty', name: { en: 'Twenty CRM', he: 'Twenty CRM' }, icon: 'twenty', connectedAt: '2026-11-21T09:00:00Z', lastSyncAt: '2026-11-30T15:00:00Z', health: 'failing', sample: false },
  ],
  day: day('2026-12-01'),
}

export const history: PersonHistory = {
  weeks: ['2026-10-19', '2026-10-26', '2026-11-02', '2026-11-09', '2026-11-16', '2026-11-23', '2026-11-30'].map((w, i) => ({
    weekStart: w, percent: i < 5 ? null : [72, 61][i - 5]!, minPercent: 70, maxPercent: 85, status: i < 5 ? 'unknown' : i === 5 ? 'inRange' : 'under',
  })),
  commitments: { kept: 3, missed: 1, renegotiated: 1, open: 2, recent: [
    { taskId: taskId('Netrefer catch-up'), title: 'Netrefer catch-up', dueAt: at('2026-11-27', '12:00'), state: 'kept', closedAt: at('2026-11-27', '11:40') },
    { taskId: taskId('Reach out to Cipher Ads'), title: 'Reach out to Cipher Ads', dueAt: at('2026-11-26', '17:00'), state: 'missed', closedAt: null },
  ] },
  moved: [{ userId: BRENDON, person: 'Brendon Spiteri', taskId: taskId('Catch-up call with Blexr'), title: 'Catch-up call with Blexr', from: at('2026-11-27', '15:00'), to: at('2026-11-30', '16:00'), reason: 'Waiting for their reply', at: at('2026-11-27', '14:50') }],
  estimateRatio: 1.3,
  clientEmails: null,
}

export const timeOff: PersonTimeOff = {
  from: '2026-09-01',
  to: '2027-06-01',
  timeZone: ZONE,
  periods: [
    { from: '2026-10-12', to: '2026-10-14', start: at('2026-10-12', '00:00'), end: at('2026-10-15', '00:00'), wholeDays: true },
    { from: '2026-12-03', to: '2026-12-03', start: at('2026-12-03', '13:00'), end: at('2026-12-03', '17:00'), wholeDays: false },
    { from: '2026-12-24', to: '2026-12-31', start: at('2026-12-24', '00:00'), end: at('2027-01-01', '00:00'), wholeDays: true },
  ],
}

/** Search over every task title in the week (never private work: there is none here). */
export function findTasks(q: string): PersonTask[] {
  const words = q.toLowerCase().split(/\s+/).filter(Boolean)
  if (!words.length) return []
  const seen = new Set<string>()
  return week.days.flatMap((d) => d.items).filter((i) => i.kind === 'task' && i.title && words.every((w) => i.title!.toLowerCase().includes(w)))
    .filter((i) => !seen.has(i.taskId!) && !!seen.add(i.taskId!))
    .map((i) => ({ taskId: i.taskId!, title: i.title!, status: 'open', horizon: 'thisWeek', fromYou: i.fromYou, nextStart: i.start, nextEnd: i.end, deadlineAt: null, completedAt: null }))
}

export const manager = DANA
