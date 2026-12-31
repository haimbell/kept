import type { NotificationsInfo, PushDevice } from '../api/notifications'
import { agentRunsOn, closedForYou } from './agents'
import { afterLive } from './live'
import { withTwenty } from './twenty'
import { firefliesFeed } from './connectionFeed'
import { cleanup } from './cleanup'
import { BRENDON, me, MOCK_NOW } from './org'
import { panel } from './panel'
import { tableFor } from './taskTable'
import { teamLoad, teamWaiting } from './teamLoad'
import * as person from './person'
import * as org from './people'
import * as hol from './holidays'

/** An action item from a meeting, waiting for the person's Accept with its time held (Fireflies). */
const meetingItem = {
  task: {
    id: '01a22bdf-0000-7000-8000-00000000f1f1', title: 'Check SSO pricing', horizon: 'thisWeek', rank: 50, tags: ['fireflies'],
    effectiveEffortSeconds: 1800, managerEffortSeconds: null, targetAt: null, deadlineAt: null, trigger: null, policy: null,
  },
  from: null,
  fit: null,
  held: [{ start: '2026-12-01T13:00:00Z', end: '2026-12-01T13:30:00Z' }],
  source: 'Fireflies · Routy + Blexr Weekly Catch-up',
}

/** Client emails a policy left unassigned, both past their deadline (MOCK_NOW 08:30Z): one Dana has room for from now, one too big for her week. */
const policy = { id: 'pol-client-email', name: 'Client email', targetMinutes: 240, deadlineMinutes: 480 }
const mission = (id: string, title: string, effort: number, summary: string, url: string | null, fit: unknown) => ({
  task: {
    id, title, horizon: 'today', rank: 50, tags: ['email'], effectiveEffortSeconds: effort, managerEffortSeconds: null,
    targetAt: '2026-11-30T15:00:00Z', deadlineAt: '2026-11-30T19:00:00Z', policy,
    trigger: { source: 'mailbox', summary, url, clientTier: null, occurredAt: '2026-11-30T11:00:00Z', detectedAt: '2026-11-30T11:02:00Z' },
  },
  fit,
})
const missions = [
  mission('01a22bdf-0000-7000-8000-00000000e1e1', 'Reply to brendon · Gmail', 1200,
    'Re: Q1 rates for the UK casino list — can you confirm the CPA before Friday? We want to lock the deal this week.',
    'https://mail.google.com/mail/u/0/#inbox/18c2f0a1b2c3d4e5',
    { fits: true, placement: [{ start: '2026-12-01T10:30:00Z', end: '2026-12-01T10:50:00Z' }], missingMinutes: 0, risk: null, moves: [] }),
  mission('01a22bdf-0000-7000-8000-00000000e2e2', 'Reply to Michael · Hotmail', 6 * 3600,
    'Hi, following up on the payout report from last month. Some numbers look off for our sub-affiliates, could you check them all?',
    null,
    { fits: false, placement: [], missingMinutes: 120, risk: 'notPlaced', moves: [] }),
]

/**
 * The API in mock mode (`npm run dev:mock`, scripts/ui-check.mjs): answers /api from the fixtures in this folder, signed
 * in as Dana with no login. A call with no answer here gets 501 and the header X-Kept-Mock: missing, so the UI check
 * fails loudly and the fixture can be added. Writes answer as the real API would, without keeping anything.
 */
export interface MockAnswer {
  status: number
  body?: unknown
}

type Route = [method: string, pattern: RegExp, answer: (m: RegExpMatchArray, query: URLSearchParams, body: unknown) => MockAnswer]
const ok = (body: unknown): MockAnswer => ({ status: 200, body })

/**
 * Push is required to use Kept (usePushGate). A real VAPID public key, so a browser can subscribe; the devices it
 * registers are kept in memory until the dev server restarts. scripts/ui-check.mjs fakes the subscription itself
 * (headless Chromium has no push service) with the endpoint MOCK_DEVICE, which is always known.
 */
export const MOCK_VAPID = 'BBW1GLG15rL3XHQVGF6a-RJNKegtkYwSVMrvHFEfVyKjkU8zwHR-YvG7VOnVLR6bf6awUbECox7lIhQk3SIqeyA'
export const MOCK_DEVICE = 'https://push.mock/ui-check'
const device = (endpoint: string, label: string): PushDevice =>
  ({ id: `dev-${devices.length + 1}`, label, endpoint, createdAt: MOCK_NOW, lastSuccessAt: MOCK_NOW, lastFailureAt: null, failures: 0 })
const devices: PushDevice[] = []
devices.push(device(MOCK_DEVICE, 'Playwright'))
const notifications = (): NotificationsInfo => ({
  publicKey: MOCK_VAPID,
  settings: { actNow: true, needsYou: true, morning: true, checkIns: true, channel: 'push' },
  devices,
  slack: { bot: false, connected: false, interactive: false, publicUrl: null },
  reminders: { key: 'firm', name: null, intervalMinutes: 60, atBlockEnd: true, bySlack: false },
})
const P = `/api/people/${BRENDON}`

/** Dana's own Today and Week: the same sample week, as her own plan (titles, chips, all of it). */
const ownWeek = person.personPlan.week
const ownDay = (date: string | null) => {
  const day = ownWeek.days.find((d) => d.date === (date ?? MOCK_NOW.slice(0, 10))) ?? ownWeek.days[1]!
  return { ...day, report: ownWeek.report }
}

const routes: Route[] = [
  ['GET', /^\/api\/setup$/, () => ok({ needsSetup: false })],
  ['GET', /^\/api\/me$/, () => ok(me)],
  ['GET', /^\/api\/auth\/providers$/, () => ok({ oidc: null })],
  ['GET', /^\/api\/auth\/invite$/, (_, q) => {
    const info = org.inviteInfo(q.get('token'))
    return info ? ok(info) : { status: 410, body: { type: 'invite-gone', title: 'This invite link was used or is out of date.' } }
  }],
  ['POST', /^\/api\/auth\/invite$/, () => ok(me)],
  ['GET', /^\/api\/teams$/, () => ok(org.teams)],
  ['GET', /^\/api\/teams\/([^/]+)\/load$/, (m) => { const l = teamLoad(m[1]!); return l ? ok(l) : { status: 404 } }],
  ['GET', /^\/api\/teams\/([^/]+)\/waiting$/, () => ok(teamWaiting)],
  ['GET', /^\/api\/people$/, () => ok(org.people)],
  ['PUT', /^\/api\/people\/([^/]+)\/time-zone$/, (m, __, body) => ok({ ...org.people.find((p) => p.id === m[1]), timeZone: (body as { timeZone: string }).timeZone })],
  ['PUT', /^\/api\/people\/([^/]+)\/country$/, (_, __, body) => ok({ country: (body as { country: string | null }).country, countryInUse: (body as { country: string | null }).country ?? 'MT' })],
  ['GET', /^\/api\/admin\/holidays\/countries$/, () => ok(hol.countries)],
  ['GET', /^\/api\/admin\/holidays$/, (_, q) => ok(hol.holidays(q.get('year') ? Number(q.get('year')) : null))],
  ['PUT', /^\/api\/admin\/holidays\/([^/]+)$/, (m, __, body) => ok(hol.setOff(m[1]!, (body as { off: boolean }).off))],
  ['POST', /^\/api\/admin\/holidays$/, (_, __, body) => ({ status: 201, body: { id: 'hol-new', localName: null, off: true, manual: true, ...(body as object) } })],
  ['DELETE', /^\/api\/admin\/holidays\/([^/]+)$/, () => ({ status: 204 })],
  ['POST', /^\/api\/people$/, (_, __, body) => {
    const input = body as { displayName: string; email: string; jobRole: string | null; access: 'member' | 'manager' | 'admin' }
    const added = { id: 'p-new', name: input.displayName, email: input.email, jobRole: input.jobRole, access: input.access, teamIds: [], lastActiveAt: null }
    return { status: 201, body: { person: added, invite: org.invite(added.id, added.email) } }
  }],
  ['POST', /^\/api\/people\/([^/]+)\/invite$/, (m) => ok(org.invite(m[1]!, org.people.find((p) => p.id === m[1])?.email ?? ''))],
  ['GET', /^\/api\/notifications$/, () => ok(notifications())],
  ['GET', /^\/api\/desktop\/downloads$/, () => ok({ mac: 'https://github.com/haimbell/kept/releases/latest/download/Kept-mac.dmg', windows: 'https://github.com/haimbell/kept/releases/latest/download/Kept-windows-setup.exe' })],
  ['GET', /^\/api\/day$/, (_, q) => ok(ownDay(q.get('date')))],
  ['GET', /^\/api\/week$/, () => ok(ownWeek)],
  ['GET', /^\/api\/agent-runs$/, (_, q) => ok({ runs: agentRunsOn(q.get('date')) })],
  ['GET', /^\/api\/github\/closed$/, () => ok({ items: closedForYou })],
  ['POST', /^\/api\/github\/closed\/[^/]+\/undo$/, () => ({ status: 204 })],
  ['GET', /^\/api\/attention$/, () => ok({ unassigned: missions, toAccept: [meetingItem], missed: [], team: [], handledToday: [], routines: [] })],
  // A change to the plan and its Undo (#201): what it pushed goes back, one old time was taken meanwhile.
  ['POST', /^\/api\/tasks$/, (_, __, body) => ({ status: 201, body: { ...(body as object), id: 'mock-added', undo: { id: 'change-add', moved: 3, earlierId: null, pushedEarlier: 0 } } })],
  ['POST', /^\/api\/tasks\/[^/]+\/move$/, (_, __, body) => {
    const start = (body as { start: string }).start
    return ok({ pastWindow: false, windowEnd: null, placed: { start, end: start }, undo: { id: 'change-move', moved: 1, earlierId: 'change-add', pushedEarlier: 3 } })
  }],
  ['PUT', /^\/api\/plan\/blocks\/([^/]+)$/, (m, __, body) => ok({ id: m[1], ...(body as object), effortSeconds: null, overlaps: [], undo: { id: 'change-drag', moved: 2, earlierId: null, pushedEarlier: 0 } })],
  ['POST', /^\/api\/plan\/changes\/([^/]+)\/undo$/, (m) => ok({
    title: m[1] === 'change-add' ? 'Test the signup page on a phone' : 'Find more SMS deals in the UK', dropped: m[1] === 'change-add', subjectBack: m[1] !== 'change-add', putBack: 2,
    left: m[1] === 'change-add' ? [{ title: 'Follow up with Brightpath about the payout check', recurring: false, why: 'taken' }] : [],
  })],
  ['POST', /^\/api\/plan\/fit$/, () => ok({ fits: true, placement: [{ start: '2026-12-01T09:00:00Z', end: '2026-12-01T10:00:00Z' }], missingMinutes: 0, risk: null, moves: [] })],
  ['GET', /^\/api\/tasks\/table$/, (_, q) => ok(tableFor(q.get('who')))],
  ['POST', /^\/api\/tasks\/[^/]+\/seen$/, () => ok({ seen: true })],
  ['GET', /^\/api\/tasks\/([^/]+)\/panel$/, (m) => { const p = panel(m[1]!); return p ? ok(p) : { status: 404 } }],
  ['PUT', /^\/api\/tasks\/[^/]+\/notes$/, (_, __, body) => ok(body)],
  ['GET', /^\/api\/incoming$/, () => ok({ items: [person.ticketDone], page: 1, pageSize: 20, hasMore: false })],
  ['POST', /^\/api\/incoming\/[^/]+\/done$/, () => ({ status: 204 })],
  ['GET', /^\/api\/morning$/, () => ok({ id: 'morning-1', date: '2026-12-01', text: 'Since yesterday: Netrefer catch-up moved to 14:00 · 2 new from Gmail', changed: true, cleanup: cleanup.tasks.length })],
  ['POST', /^\/api\/morning\/[^/]+\/dismiss$/, () => ({ status: 204 })],
  ['GET', /^\/api\/cleanup$/, () => ok(cleanup)],
  ['POST', /^\/api\/cleanup$/, (_, __, body) => {
    const answers = (body as { answers: { answer: string }[] }).answers
    const n = (a: string) => answers.filter((x) => x.answer === a).length
    return ok({ done: n('done'), moved: n('stillOn'), waiting: n('waiting'), dropped: n('notRelevant'), skipped: cleanup.tasks.length - answers.length })
  }],
  ['GET', /^\/api\/sources\/status$/, () => ok({ sources: [], team: [] })],
  ['POST', /^\/api\/commitments\/([^/]+)\/reschedule$/, (m, __, body) => ok({ id: `${m[1]}-next`, dueAt: (body as { dueAt: string }).dueAt, estimateSeconds: 900, state: 'open' })],
  ['GET', /^\/api\/commitments\/summary$/, () => ok({ kept: 3, due: 5, pastWindowTaskIds: person.personPlan.pastWindow })],
  ['GET', /^\/api\/routines$/, () => ok([])],
  ['GET', /^\/api\/connections\/[^/]+\/feed$/, () => ok(firefliesFeed)],
  ['GET', /^\/api\/sources\/providers$/, () => ok({ providers: [] })],
  ['GET', /^\/api\/connections$/, () => ok({ googleConfigured: false, mailboxPoliciesOn: false, crmConnected: false, mine: [], org: [], webhooks: [] })],
  ['GET', /^\/api\/connections\/slack$/, () => ok({ configured: false, settings: null })],
  ['GET', /^\/api\/mcp\/clients$/, () => ok([])],
  ['GET', /^\/api\/mcp\/info$/, () => ok({ mcpUrl: 'https://kept.example.com/mcp', scopes: ['plan:read'], toolCallsLast30Days: 0, responseTokensLast30Days: 0 })],
  // The GitHub App not created yet: the admin's card with the one-click manifest button.
  ['GET', /^\/api\/connector-apps$/, () => ok([{
    key: 'github', name: { en: 'GitHub App', he: 'אפליקציית GitHub' }, configured: false, providers: ['github'], clientId: null, hasSecret: false,
    hasSigningSecret: false, sources: { clientId: null, clientSecret: null, signingSecret: null }, redirectUri: 'https://kept.example.com/api/connections/github/callback',
    eventsUrl: 'https://kept.example.com/api/github/webhook', scopes: [], docs: 'https://github.com/haimbell/kept/blob/main/docs/connectors/github.md',
    consoleUrl: 'https://github.com/settings/apps', updatedAt: null,
    assist: { kind: 'manifestPost', startPath: '/api/connector-apps/github/manifest/start', url: null, values: [], steps: [
      { en: 'Create the GitHub app under the organisation whose repositories you track: GitHub opens with everything filled in. The app is private, so it installs only on the account that owns it.', he: '' },
      { en: 'Pick the repositories, or all of them, to install it on. Add more repositories any time.', he: '' },
      { en: 'Each person then connects their own GitHub account under Your connections.', he: '' },
    ] },
  }])],
  ['POST', /^\/api\/notifications\/devices$/, (_, __, body) => {
    const input = body as { endpoint: string; label: string }
    const found = devices.find((d) => d.endpoint === input.endpoint) ?? device(input.endpoint, input.label)
    if (!devices.includes(found)) devices.push(found)
    return ok(found)
  }],
  ['GET', new RegExp(`^${P}/week$`), () => ok(person.brendonWeek)],
  ['GET', new RegExp(`^${P}/history$`), () => ok(person.history)],
  ['GET', new RegExp(`^${P}/plan$`), () => ok(person.brendonPlan)],
  ['GET', new RegExp(`^${P}/today$`), () => ok(person.today)],
  ['GET', new RegExp(`^${P}/time-off$`), () => ok(person.inMalta(person.timeOff))],
  ['GET', new RegExp(`^${P}/routines$`), () => ok([])],
  ['GET', new RegExp(`^${P}/tasks$`), (_, q) => ok(person.findTasks(q.get('q') ?? ''))],
  ['GET', new RegExp(`^${P}/tasks/([^/]+)/priority$`), (m) => ok({ taskId: m[1], horizon: 'thisWeek', rank: 50 })],
  ['PUT', new RegExp(`^${P}/tasks/([^/]+)/priority$`), (m, _, body) => ok({ taskId: m[1], ...(body as object) })],
  ['GET', new RegExp(`^${P}/reminder-level$`), () => ok({ userId: BRENDON, levelId: null, effectiveLevelId: 'firm' })],
  // My chatbot: one personal token and Claude signed in. The agent-setup command's code is made up.
  ['GET', /^\/api\/mcp\/info$/, () => ok({ mcpUrl: 'https://kept.halden.example/mcp', scopes: ['plan:read', 'tasks:write', 'manager'], toolCallsLast30Days: 214, responseTokensLast30Days: 180000 })],
  ['GET', /^\/api\/mcp\/tokens$/, () => ok([{ id: 'tok-1', name: 'Cursor', prefix: 'kept_pat_x7Qa', scopes: ['plan:read', 'tasks:write'], createdAt: '2026-11-20T09:00:00Z', expiresAt: '2027-02-18T09:00:00Z', lastUsedAt: '2026-12-01T07:55:00Z' }])],
  ['GET', /^\/api\/mcp\/clients$/, () => ok([{ id: 'cl-1', name: 'Claude', scopes: ['plan:read', 'tasks:write'], createdAt: '2026-11-18T10:00:00Z', lastUsedAt: '2026-12-01T08:10:00Z' }])],
  ['POST', /^\/api\/mcp\/agent-setup$/, () => ok({ command: 'curl -fsSL -X POST https://kept.halden.example/api/agent-setup/kept_setup_CfDJ8Mock0nly4UiCheckXq2v9Lw7RkTb3NhPz | sh', expiresAt: '2026-12-01T08:40:00Z' })],
  ['GET', /^\/api\/reminder-levels$/, () => ok([
    { id: 'gentle', key: 'gentle', name: null, intervalMinutes: 180, atBlockEnd: false, bySlack: false, isDefault: false, people: 0 },
    { id: 'firm', key: 'firm', name: null, intervalMinutes: 60, atBlockEnd: true, bySlack: false, isDefault: true, people: 0 },
    { id: 'relentless', key: 'relentless', name: null, intervalMinutes: 30, atBlockEnd: true, bySlack: true, isDefault: false, people: 0 },
  ])],
]

/** kept-mock-attention=doesnt-fit (ui-check doesnt-fit): work Dana gave Brendon that can't be done this week, because he is off. */
const doesntFit = {
  id: 'fm-1', taskId: 'fit-1', title: 'Test the signup page on a phone', personId: BRENDON, person: 'Brendon', frame: 'thisWeek', frameEnd: '2026-12-06T22:00:00Z',
  reason: 'away', awayUntil: '2026-12-07', suggested: { start: '2026-12-07T07:00:00Z', end: '2026-12-07T07:20:00Z' }, timeZone: 'Asia/Jerusalem', at: MOCK_NOW,
}

/** kept-mock-attention=moved (ui-check today-missed): a missed commitment Kept has already placed again, in the strip's first three. */
function withMovedMiss(cookie: string, path: string, found: MockAnswer): MockAnswer {
  if (cookie.includes('kept-mock-attention=doesnt-fit') && path === '/api/attention') return { ...found, body: { ...(found.body as object), unassigned: [], doesntFit: [doesntFit] } }
  if (!cookie.includes('kept-mock-attention=moved') || path !== '/api/attention' || found.status !== 200) return found
  return { ...found, body: { ...(found.body as object), unassigned: [], missed: [person.movedMiss] } }
}

export function answer(method: string, url: string, body: unknown, cookie = ''): MockAnswer | null {
  const { pathname, searchParams } = new URL(url, 'http://mock')
  // kept-mock-language=he (ui-check undo-done-he): the same person with Kept in Hebrew.
  if (pathname === '/api/me' && method === 'GET' && cookie.includes('kept-mock-language=he')) return ok({ ...me, language: 'he' })
  for (const [m, pattern, respond] of routes) {
    const match = m === method ? pathname.match(pattern) : null
    if (match) return withMovedMiss(cookie, pathname, withTwenty(cookie, pathname, afterLive(cookie, pathname, searchParams, respond(match, searchParams, body))))
  }
  return null
}
