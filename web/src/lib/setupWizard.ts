import { isAdmin, type CurrentUser } from '../api/auth'
import type { RecurringRange, SetupStep } from '../api/setup'
import type { ProviderInfo } from '../api/sources'
import type { TeamTemplate } from '../api/templates'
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
 * Picking a team template fills "Main recurring work" with the template's rows. Rows the person typed themselves
 * stay (after the template's); rows that came from the template picked before are replaced. Same titles merge.
 */
export function prefillRecurring(current: RecurringRange[], previous: TeamTemplate | null, next: TeamTemplate): RecurringRange[] {
  const fromPrevious = new Set((previous?.recurring ?? []).map((r) => r.title.trim().toLowerCase()))
  const fromNext = new Set(next.recurring.map((r) => r.title.trim().toLowerCase()))
  const own = current.filter((r) => {
    const title = r.title.trim().toLowerCase()
    return title && !fromPrevious.has(title) && !fromNext.has(title)
  })
  return [...next.recurring.map((r) => ({ title: r.title, minHours: r.minHours, maxHours: r.maxHours })), ...own].slice(0, 10)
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
