import type { IncomingItem } from '../api/incoming'
import type { Block, CalendarEventView, DayView } from '../api/plan'
import type { ManagerDay, ManagerItem, PersonHistory, PersonPlan, PersonTask, PersonTimeOff, PersonToday, PersonWeek, Weekday } from '../api/team'
import { PRIVATE_TITLE } from '../lib/privateTitle'
import { MOCK_NOW, ZONE, OFFSET, BRENDON } from './org'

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
    ...followUps('2026-12-01', '09:00', 3),
    // Done in Twenty: the reply set the ticket pending at 10:10.
    { kind: 'task', from: '09:55', to: '10:10', title:'Reply on #5743 Add Blaxtars program to catalog · Vegaskings' },
    { kind: 'task', from: '10:30', to: '10:45', title: 'Schedule calls with the new affiliates' },
    { kind: 'task', from: '10:45', to: '12:00', title: 'Onboard TrafficKnights brands onto the platform', fromYou: true },
    { kind: 'busy', from: '12:00', to: '13:00' },
    { kind: 'task', from: '13:00', to: '15:00', title: 'Find more SMS deals in the UK', fromYou: true },
    { kind: 'task', from: '15:00', to: '16:30', title: 'Explore new content ideas and marketing opportunities' },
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
    { from: '2026-10-12', to: '2026-10-14', start: at('2026-10-12', '00:00'), end: at('2026-10-15', '00:00'), wholeDays: true, source: 'calendar' },
    { from: '2026-12-03', to: '2026-12-03', start: at('2026-12-03', '13:00'), end: at('2026-12-03', '17:00'), wholeDays: false, source: 'calendar' },
    // Malta's holidays come from Kept; Brendon's own leave around Christmas is cut around the public holiday.
    { from: '2026-12-08', to: '2026-12-08', start: at('2026-12-08', '00:00'), end: at('2026-12-09', '00:00'), wholeDays: true, source: 'publicHoliday', name: 'Immaculate Conception', country: 'MT' },
    { from: '2026-12-13', to: '2026-12-13', start: at('2026-12-13', '00:00'), end: at('2026-12-14', '00:00'), wholeDays: true, source: 'publicHoliday', name: 'Republic Day', country: 'MT' },
    { from: '2026-12-24', to: '2026-12-24', start: at('2026-12-24', '00:00'), end: at('2026-12-25', '00:00'), wholeDays: true, source: 'calendar' },
    { from: '2026-12-25', to: '2026-12-25', start: at('2026-12-25', '00:00'), end: at('2026-12-26', '00:00'), wholeDays: true, source: 'publicHoliday', name: 'Christmas Day', country: 'MT' },
    { from: '2026-12-26', to: '2026-12-31', start: at('2026-12-26', '00:00'), end: at('2027-01-01', '00:00'), wholeDays: true, source: 'calendar' },
    { from: '2027-01-01', to: '2027-01-01', start: at('2027-01-01', '00:00'), end: at('2027-01-02', '00:00'), wholeDays: true, source: 'publicHoliday', name: "New Year's Day", country: 'MT' },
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


/**
 * Due times, targets, waiting replies and where tasks came from, for the plan drawn like his own week. On Tuesday (MOCK_NOW)
 * the content ideas are overdue since Monday and the SMS deals run past their noon target (report.atRisk), so "late" (#184).
 */
const details: Record<string, { due?: string; target?: string; waiting?: boolean; done?: boolean; source?: { kind: string; label: string | null } }> = {
  'Reply on #5743 Add Blaxtars program to catalog · Vegaskings': { done: true, source: { kind: 'twenty', label: '#5743' } },
  'Find more SMS deals in the UK': { due: at('2026-12-02', '17:00'), target: at('2026-12-01', '12:00'), source: { kind: 'person', label: 'Dana Levi' } },
  'Explore new content ideas and marketing opportunities': { due: at('2026-11-30', '16:24') },
  'Onboard TrafficKnights brands onto the platform': { waiting: true, source: { kind: 'person', label: 'Dana Levi' } },
  'Discuss SMS traffic with Ostra': { due: at('2026-12-02', '12:00'), source: { kind: 'person', label: 'Dana Levi' } },
  'Catch-up call with Blexr': { due: at('2026-11-30', '17:00'), source: { kind: 'email', label: null } },
  'Netrefer catch-up': { source: { kind: 'slack', label: null } },
}

function planDay(m: ManagerDay): DayView {
  const blocks: Block[] = m.items.filter((i) => i.kind === 'task').map((i) => {
    const d = details[i.title!] ?? {}
    const lead = i.title!.startsWith('Follow up on new lead')
    return {
      id: `blk-${i.taskId}-${i.start}`, start: i.start, end: i.end, blockType: d.due ? 'deadline' : 'focus', pinned: false, part: 1, partCount: 1, recurring: null,
      task: {
        id: i.taskId!, title: i.title!, timeClass: d.due ? 'deadlineBound' : 'flexible', horizon: lead ? 'today' : 'thisWeek', rank: lead ? 60 : 50, tags: lead ? ['lead'] : [],
        sources: d.source ? [{ ...d.source, url: null }] : lead ? [{ kind: 'twenty', label: null, url: null }] : [], targetAt: d.target ?? null, deadlineAt: d.due ?? null,
        context: null, effortSeconds: (new Date(i.end).getTime() - new Date(i.start).getTime()) / 1000, goalId: null, waiting: !!d.waiting, done: !!d.done,
      },
    }
  })
  const events: CalendarEventView[] = m.items.filter((i) => i.kind === 'busy' || i.kind === 'off').map((i) => ({
    id: `ev-${i.start}`, title: '', start: i.start, end: i.end, allDay: false, kind: i.kind === 'off' ? 'leave' : 'meeting', fixed: true, audience: 'none', lateness: 'lateIsOk', url: null, blocksOverride: null,
  }))
  const minutes = (xs: { start: string; end: string }[]) => xs.reduce((n, x) => n + (new Date(x.end).getTime() - new Date(x.start).getTime()) / 60_000, 0)
  const working = minutes(m.workingHours)
  const meeting = minutes(events.filter((e) => e.kind === 'meeting'))
  const task = minutes(blocks)
  const off = minutes(events.filter((e) => e.kind === 'leave'))
  return {
    date: m.date, timeZone: ZONE, dayStart: m.dayStart, dayEnd: m.dayEnd, workingHours: m.workingHours, events, blocks, shoulders: [], constants: [],
    free: m.items.filter((i) => i.kind === 'free').map((i) => ({ start: i.start, end: i.end })),
    summary: { workingMinutes: working, availableMinutes: working - off, meetingMinutes: meeting, taskMinutes: task, plannedMinutes: meeting + task, shoulderMinutes: 0, switchCount: 0, switchMinutes: 0, prepMinutes: 0, wrapUpMinutes: 0, actualMinutes: 0, freeMinutes: working - off - meeting - task, constantMinutes: 0 },
    now: null, report: null,
  }
}

/** The ticket on Today's done block, in Incoming: Kept marked it done when the reply set it pending in Twenty. */
export const ticketDone: IncomingItem = {
  id: 'in-ticket-5743', provider: 'twenty', kind: 'messageAwaitingReply', title: '#5743 Add Blaxtars program to catalog', snippet: 'Support ticket · Vegaskings · quick',
  url: null, actorName: 'Darren', channel: 'Vegaskings', occurredAt: at('2026-12-01', '09:50'), receivedAt: at('2026-12-01', '09:51'), dueAt: null,
  urgency: 'normal', resolvedInSource: true, outcome: 'created', decidedBy: 'ai', reason: 'A client asking to add a program to the catalog; about 15 min',
  effortMinutes: 15, minBlockMinutes: null, context: null,
  work: { id: taskId('Reply on #5743 Add Blaxtars program to catalog · Vegaskings'), title: 'Reply on #5743 Add Blaxtars program to catalog · Vegaskings', status: 'done',
    ownerId: null, targetAt: null, deadlineAt: null, fromPolicy: false, plannedAt: null },
  assignedElsewhere: false, sources: [], suggestDone: false, feedback: 'none', external: true,
}

export const personPlan: PersonPlan = {
  week: { start: WEEK_START, timeZone: ZONE, days: week.days.map(planDay), report: { notFitted: [], switchCount: 0, moves: [], recurringBelowMinimum: [], atRisk: [
    { taskId: taskId('Find more SMS deals in the UK'), title: 'Find more SMS deals in the UK', kind: 'pastTarget', plannedEnd: at('2026-12-01', '15:00'), targetAt: at('2026-12-01', '12:00'), deadlineAt: at('2026-12-02', '17:00') },
  ] } },
  fromYou: [...new Set(week.days.flatMap((d) => d.items).filter((i) => i.fromYou && i.taskId).map((i) => i.taskId!))],
  pastWindow: [taskId('Catch-up call with Blexr')],
  rooms: Object.fromEntries(week.days.map((d) => [d.date, d.constants])),
}

/**
 * Brendon works from Malta, an hour behind Dana: his sample week on the same clock times, moved into his zone, so the
 * Person page shows his hours on both clocks.
 */
export const MALTA = 'Europe/Malta'
const shiftedIso = /^\d{4}-\d{2}-\d{2}T[\d:.]+Z$/
export function inMalta<T>(value: T): T {
  const walk = (v: unknown, key?: string): unknown => {
    if (typeof v === 'string') return key === 'timeZone' ? MALTA : shiftedIso.test(v) ? new Date(Date.parse(v) + 3_600_000).toISOString() : v
    if (Array.isArray(v)) return v.map((x) => walk(x))
    if (v && typeof v === 'object') return Object.fromEntries(Object.entries(v).map(([k, x]) => [k, walk(x, k)]))
    return v
  }
  return walk(value) as T
}
export const brendonWeek: PersonWeek = inMalta({ ...week, person: { ...week.person, country: 'MT' } })

/**
 * What Dana sees of his plan (PersonPlanModule.Redact, #195). Monday is past: most of its lead follow-ups and the Blexr
 * call are done, the rest started; meetings show their titles; an hour he had for content is half "Personal · busy" (a
 * private task) and half work since dropped (plain busy); Wednesday has a meeting from his private calendar.
 */
const meetingTitles: Record<string, string> = { [at('2026-11-30', '09:00')]: 'Weekly commercial sync', [at('2026-12-01', '12:00')]: 'Pipeline review with Dana' }
const doneSince = new Set(['Catch-up call with Blexr', ...leads.slice(3).map((l) => `Follow up on new lead · ${l}`)])
const meeting = (start: string, end: string, title: string): CalendarEventView => ({
  id: `ev-${start}`, title, start, end, allDay: false, kind: 'meeting', fixed: true, audience: title && title !== PRIVATE_TITLE ? 'internal' : 'none', lateness: 'lateIsOk', url: null, blocksOverride: null,
})
function asManagerSees(p: PersonPlan): PersonPlan {
  const days = p.week.days.map((d): DayView => {
    const gone = d.blocks.filter((b) => d.date === WEEK_START && b.task?.title === 'Resume promoting previously created content')
    const blocks = d.blocks.filter((b) => !gone.includes(b)).map((b) => (b.task && doneSince.has(b.task.title) ? { ...b, task: { ...b.task, done: true } } : b))
    const events = [
      ...d.events.map((e) => (meetingTitles[e.start] ? meeting(e.start, e.end, meetingTitles[e.start]!) : e)),
      ...gone.flatMap((b) => {
        const half = new Date((Date.parse(b.start) + Date.parse(b.end)) / 2).toISOString()
        return [meeting(b.start, half, PRIVATE_TITLE), meeting(half, b.end, '')]
      }),
      ...(d.date === '2026-12-02' ? [meeting(at(d.date, '14:00'), at(d.date, '15:00'), PRIVATE_TITLE)] : []),
    ].sort((a, b) => a.start.localeCompare(b.start))
    return { ...d, blocks, events }
  })
  return { ...p, week: { ...p.week, days } }
}
/** Each task block's state, as the server sets it: done; started when its task has a block that began before now; else not started. */
function withStates(p: PersonPlan): PersonPlan {
  const blocks = p.week.days.flatMap((d) => d.blocks)
  const started = new Set(blocks.filter((b) => b.task && Date.parse(b.start) < Date.parse(MOCK_NOW)).map((b) => b.task!.id))
  const state = (b: Block): Block => (b.task ? { ...b, state: b.task.done ? 'done' : started.has(b.task.id) ? 'started' : 'notStarted' } : b)
  return { ...p, week: { ...p.week, days: p.week.days.map((d) => ({ ...d, blocks: d.blocks.map(state) })) } }
}
export const brendonPlan: PersonPlan = withStates(inMalta(asManagerSees(personPlan)))

/** A commitment that lapsed on Monday and that the plan has already put at 10:30 today: "Kept moved it to 10:30" (#184). */
export const movedMiss = {
  commitmentId: 'cm-affiliates', dueAt: at('2026-11-30', '13:40'), fit: null,
  placed: [{ start: at('2026-12-01', '10:30'), end: at('2026-12-01', '10:45') }],
  task: {
    id: taskId('Schedule calls with the new affiliates'), title: 'Schedule calls with the new affiliates', horizon: 'today', rank: 50, tags: [],
    effectiveEffortSeconds: 900, managerEffortSeconds: null, targetAt: null, deadlineAt: at('2026-12-02', '17:00'), trigger: null, policy: null,
  },
}
