import { isAdmin, type CurrentUser } from '../api/auth'
import type { Weekday } from '../api/member'
import type { RecurringRange, SetupStep } from '../api/setup'
import type { ProviderInfo } from '../api/sources'
import type { DayPattern, TeamTemplate } from '../api/templates'
import type { IconName } from '../components/Icon.vue'

/**
 * The setup wizard (design: Setup): Account → Your team & week → Connect → AI → Chatbot → Start. An admin sees every
 * step; an invited member gets the short version (their week, their own connections, their chatbot). Every step
 * after the account can be skipped. Progress lives on the server (CurrentUser.setup), so a refresh resumes.
 */
export const adminSteps: SetupStep[] = ['week', 'connect', 'ai', 'chatbot', 'start']
export const memberSteps: SetupStep[] = ['week', 'connect', 'chatbot', 'start']

/** Where the OAuth callbacks land when a connection is started from the wizard (on the server's allow-list). */
export const wizardReturnTo = '/setup/connect'

export function stepsFor(user: CurrentUser | null): SetupStep[] {
  return isAdmin(user) ? adminSteps : memberSteps
}

export function isStep(value: unknown): value is SetupStep {
  return typeof value === 'string' && (adminSteps as string[]).includes(value)
}

/** The step after this one, or null on the last. */
export function nextStep(steps: SetupStep[], current: SetupStep): SetupStep | null {
  const i = steps.indexOf(current)
  return i >= 0 && i < steps.length - 1 ? steps[i + 1]! : null
}

/** The step before this one, or null on the first (the account is done and can't be gone back to). */
export function previousStep(steps: SetupStep[], current: SetupStep): SetupStep | null {
  const i = steps.indexOf(current)
  return i > 0 ? steps[i - 1]! : null
}

/** Where to resume: the saved step when this person has it, else the first. */
export function resumeStep(user: CurrentUser | null): SetupStep {
  const steps = stepsFor(user)
  const saved = user?.setup?.step
  return saved && steps.includes(saved) ? saved : steps[0]!
}

/** Signed in and the wizard isn't finished or skipped yet. */
export function setupUnfinished(user: CurrentUser | null): boolean {
  return !!user && !!user.setup && !user.setup.completedAt
}

export type SetupRoute = { name: 'setup-step'; params: { step: SetupStep } }

/**
 * The router's setup rule, for a signed-in person. Unfinished: landing on Today goes to the wizard instead, once
 * per page load (after "Later", Today shows a link back). A step this person doesn't have (a member opening the AI
 * step) goes to their own resume step. Everything else is left alone.
 */
export function setupRedirect(user: CurrentUser | null, to: { name?: unknown; params?: Record<string, unknown> }, sentThisLoad: boolean): SetupRoute | null {
  if (!user) return null
  if (to.name === 'setup-step') {
    const step = to.params?.step
    return isStep(step) && stepsFor(user).includes(step) ? null : { name: 'setup-step', params: { step: resumeStep(user) } }
  }
  if (to.name === 'today' && setupUnfinished(user) && !sentThisLoad) return { name: 'setup-step', params: { step: resumeStep(user) } }
  return null
}

// ---- Default working days ----

const isoWeek: Weekday[] = ['monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday', 'sunday']

/**
 * Time zones whose usual weekend isn't Saturday and Sunday (ISO days: 5 = Friday, 6 = Saturday), for when the browser
 * locale says nothing about where the person is. Most are Friday and Saturday, so the week runs Sunday to Thursday.
 */
const zoneWeekends: Record<string, number[]> = {
  'Asia/Jerusalem': [5, 6], 'Asia/Tel_Aviv': [5, 6], 'Asia/Gaza': [5, 6], 'Asia/Hebron': [5, 6],
  'Asia/Riyadh': [5, 6], 'Asia/Kuwait': [5, 6], 'Asia/Qatar': [5, 6], 'Asia/Bahrain': [5, 6], 'Asia/Muscat': [5, 6],
  'Asia/Aden': [5, 6], 'Asia/Baghdad': [5, 6], 'Asia/Amman': [5, 6], 'Asia/Damascus': [5, 6], 'Asia/Dhaka': [5, 6],
  'Africa/Cairo': [5, 6], 'Africa/Tripoli': [5, 6], 'Africa/Khartoum': [5, 6], 'Africa/Algiers': [5, 6],
  'Asia/Tehran': [5], 'Asia/Kabul': [4, 5],
}

/** The locale's weekend from Intl weekInfo (getWeekInfo() in newer engines, weekInfo in older ones), or null. */
function localeWeekend(tag: string): number[] | null {
  try {
    const locale = new Intl.Locale(tag) as Intl.Locale & { getWeekInfo?: () => { weekend: number[] }; weekInfo?: { weekend: number[] } }
    const info = locale.getWeekInfo?.() ?? locale.weekInfo
    return info?.weekend?.length ? info.weekend : null
  } catch {
    return null
  }
}

/**
 * A first guess at someone's working days, before they've saved their own: the time zone when it says (Asia/Jerusalem
 * → Sunday to Thursday), else the browser locale's weekend via Intl weekInfo (he-IL → Sunday to Thursday), else
 * Monday to Friday. Returned Sunday first, like the day picker.
 */
export function defaultWorkingDays(timeZone: string, languages: readonly string[] = []): Weekday[] {
  const weekend = zoneWeekends[timeZone] ?? languages.map(localeWeekend).find((w) => w) ?? [6, 7]
  const days = isoWeek.filter((_, i) => !weekend.includes(i + 1))
  return [...days.filter((d) => d === 'sunday'), ...days.filter((d) => d !== 'sunday')]
}

const weekOrder: Weekday[] = ['sunday', 'monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday']

/**
 * Working days in the order the week runs: from the day after the longest break (Sunday to Thursday starts on Sunday,
 * Tuesday to Saturday on Tuesday). The same order the server counts template days in.
 */
export function orderedWeek(days: readonly Weekday[]): Weekday[] {
  const set = weekOrder.filter((d) => days.includes(d))
  if (set.length === 0 || set.length === 7) return set.length === 7 ? [...weekOrder.slice(1), 'sunday'] : []
  const gap = (d: Weekday) => {
    const i = weekOrder.indexOf(d)
    let n = 0
    while (n < 7 && !set.includes(weekOrder[(i - n - 1 + 7) % 7]!)) n++
    return n
  }
  const start = [...set].sort((a, b) => gap(b) - gap(a) || ((weekOrder.indexOf(a) + 6) % 7) - ((weekOrder.indexOf(b) + 6) % 7))[0]!
  const s = weekOrder.indexOf(start)
  return [...set].sort((a, b) => ((weekOrder.indexOf(a) - s + 7) % 7) - ((weekOrder.indexOf(b) - s + 7) % 7))
}

/** A template constant's days on a working week the person is still choosing (the wizard), as the server will add it. */
export function patternDays(pattern: DayPattern, workingDays: readonly Weekday[]): Weekday[] {
  const week = orderedWeek(workingDays.length ? workingDays : ['monday', 'tuesday', 'wednesday', 'thursday', 'friday'])
  if (!pattern.picks) return pattern.exceptLast && week.length > 1 ? week.slice(0, -1) : week
  const at = [...new Set(pattern.picks.map((i) => (i < 0 ? week.length + i : i)).filter((i) => i >= 0 && i < week.length))].sort((a, b) => a - b)
  return at.length ? at.map((i) => week[i]!) : [week[0]!]
}

// ---- Team templates ----

/** Each team's colour (the existing tokens) and icon on the template cards. */
const teamLooks: Record<string, { icon: IconName; tone: string }> = {
  engineering: { icon: 'code', tone: 'deadline' },
  support: { icon: 'inbox', tone: 'risk' },
  customersuccess: { icon: 'person', tone: 'client' },
  sales: { icon: 'crm', tone: 'ok' },
  marketing: { icon: 'chat', tone: 'strict' },
  operations: { icon: 'recurring', tone: 'constant' },
  finance: { icon: 'policy', tone: 'due' },
}
const tones = ['deadline', 'risk', 'client', 'ok', 'strict', 'constant', 'due']

/** "customer-success", "customerSuccess", "Customer Success" → "customersuccess". */
export const teamSlug = (key: string) => key.toLowerCase().replace(/[^a-z]/g, '')

export function teamLook(key: string, index = 0): { icon: IconName; tone: string } {
  return teamLooks[teamSlug(key)] ?? { icon: 'team', tone: tones[index % tones.length]! }
}

/**
 * Picking a team template no longer fills "Main recurring work": its rows are offered as suggestions the person ticks
 * (a placeholder nobody chose is a meaningless box on their plan). Switching templates drops the rows ticked from
 * the previous one, unless the new one offers the same title; rows the person typed stay.
 */
export function prefillRecurring(current: RecurringRange[], previous: TeamTemplate | null, next: TeamTemplate): RecurringRange[] {
  const fromPrevious = new Set((previous?.recurring ?? []).map((r) => r.title.trim().toLowerCase()))
  const fromNext = new Set(next.recurring.map((r) => r.title.trim().toLowerCase()))
  return current.filter((r) => {
    const title = r.title.trim().toLowerCase()
    return title && (!fromPrevious.has(title) || fromNext.has(title))
  })
}

/** Whether a suggestion is ticked: a row with its title (any case) is in the list. */
export function hasRecurring(current: RecurringRange[], title: string): boolean {
  const key = title.trim().toLowerCase()
  return current.some((r) => r.title.trim().toLowerCase() === key)
}

/** Ticks or unticks a template's suggestion: adds it with its range and note, or takes its row out. Up to 10 rows. */
export function toggleRecurring(current: RecurringRange[], suggestion: RecurringRange): RecurringRange[] {
  if (hasRecurring(current, suggestion.title)) {
    const key = suggestion.title.trim().toLowerCase()
    return current.filter((r) => r.title.trim().toLowerCase() !== key)
  }
  if (current.length >= 10) return current
  return [...current, { title: suggestion.title, minHours: suggestion.minHours, maxHours: suggestion.maxHours, note: suggestion.note ?? null }]
}

/** The template's suggested constants, all kept (ticked) until the person unticks one. */
export function keptConstants(team: TeamTemplate): Record<string, boolean> {
  return Object.fromEntries(team.constants.map((c) => [c.key, true]))
}

// ---- Connect: the most useful sources for the team ----

const usefulSources: Record<string, string[]> = {
  engineering: ['google-calendar', 'github', 'jira', 'slack', 'confluence', 'gmail'],
  support: ['gmail-shared', 'gmail', 'slack', 'google-calendar', 'twenty', 'jira'],
  customersuccess: ['gmail', 'google-calendar', 'twenty', 'slack', 'gmail-shared', 'confluence'],
  sales: ['gmail', 'google-calendar', 'twenty', 'slack', 'confluence'],
  marketing: ['google-calendar', 'slack', 'confluence', 'gmail', 'jira'],
  operations: ['google-calendar', 'gmail', 'slack', 'confluence', 'gmail-shared', 'jira'],
  finance: ['gmail', 'google-calendar', 'gmail-shared', 'slack', 'confluence'],
}
const defaultSources = ['google-calendar', 'gmail', 'slack', 'confluence', 'github', 'twenty']

/**
 * The gallery on Connect: sources from the catalog, the team's most useful first, at most `limit`. Members see
 * only their own (user) sources; admins also the company ones. Webhooks belong to policies, not here.
 */
export function suggestedSources(providers: ProviderInfo[], team: string | null, admin: boolean, limit = 6): ProviderInfo[] {
  const order = (team && usefulSources[teamSlug(team)]) || defaultSources
  const rank = (p: ProviderInfo) => {
    const i = order.indexOf(p.provider)
    return i < 0 ? order.length : i
  }
  return providers
    .filter((p) => p.provider !== 'webhook' && (p.scope === 'user' || admin))
    .map((p, i) => ({ p, i }))
    .sort((a, b) => rank(a.p) - rank(b.p) || a.i - b.i)
    .slice(0, limit)
    .map(({ p }) => p)
}
