// Looks at screens with mock data: no API, database or login (vite --mode mock, src/mock). For every page below, at desktop
// and phone size, it pins the browser clock to the mock's now, waits for the page to settle and saves a full-page
// screenshot; it fails when the page logs an error, calls an /api the mock doesn't answer, or scrolls sideways.
//   npm run ui-check [-- name filter] [-- --out <dir>]     screenshots go to web/ui-check/ (git-ignored) by default
import { mkdir } from 'node:fs/promises'
import { chromium, devices } from 'playwright'
import { createServer } from 'vite'

const args = process.argv.slice(2)
const outAt = args.indexOf('--out')
const out = outAt >= 0 ? args.splice(outAt, 2)[1] : new URL('../ui-check/', import.meta.url).pathname
const only = args[0]
const now = '2026-12-01T08:30:00Z' // src/mock/org.ts MOCK_NOW
const brendon = '01a22bdf-8b17-7125-aa73-1f409ab6f07a'
const vapid = 'BBW1GLG15rL3XHQVGF6a-RJNKegtkYwSVMrvHFEfVyKjkU8zwHR-YvG7VOnVLR6bf6awUbECox7lIhQk3SIqeyA' // src/mock/api.ts MOCK_VAPID

const sizes = {
  desktop: { viewport: { width: 1440, height: 900 }, deviceScaleFactor: 1 },
  phone: { ...devices['Pixel 7'] },
}

/** Each page: its path and, optionally, what to do there before the shot (named so its picture is separate) and the one size it needs. */
const pages = [
  { name: 'today', path: '/today' },
  { name: 'today-week', path: '/today?view=week' },
  { name: 'today-group', path: '/today', only: 'desktop', act: (p) => p.locator('.wide .blk', { hasText: 'tasks' }).first().click() },
  { name: 'today-group-open', path: '/today', only: 'desktop', act: async (p) => { await p.locator('.wide .blk', { hasText: 'tasks' }).first().click(); await p.locator('.tgl-item').first().click() } },
  { name: 'today-accept', path: '/today?attention=all' },
  // Overdue and late chips on the plan; a missed commitment Kept already moved, with Confirm and Pick another time (#184).
  { name: 'today-missed', path: '/today', cookie: 'kept-mock-attention=moved' },
  { name: 'today-missed-form', path: '/today?attention=m:cm-affiliates', only: 'desktop', cookie: 'kept-mock-attention=moved' },
  // Work given to someone that can't be done in time (#200): the strip, the choice, another date and another person.
  { name: 'doesnt-fit-strip', path: '/today', only: 'desktop', cookie: 'kept-mock-attention=doesnt-fit' },
  { name: 'doesnt-fit', path: '/today?attention=f:fit-1', cookie: 'kept-mock-attention=doesnt-fit' },
  { name: 'doesnt-fit-date', path: '/today?attention=f:fit-1', only: 'desktop', cookie: 'kept-mock-attention=doesnt-fit', act: (p) => p.getByRole('button', { name: 'Pick another date', exact: true }).click() },
  { name: 'doesnt-fit-person', path: '/today?attention=f:fit-1', only: 'phone', cookie: 'kept-mock-attention=doesnt-fit', act: (p) => p.getByRole('button', { name: 'Give it to someone else' }).click() },
  { name: 'doesnt-fit-he', path: '/today?attention=f:fit-1', cookie: 'kept-mock-attention=doesnt-fit; kept-mock-language=he' },
  // My agents (#150): the agents lane beside the plan; on a phone, its own calendar a swipe away. A run on a task with no room in the plan opens it.
  { name: 'today-agents', path: '/today', only: 'phone', act: async (p) => { await p.emulateMedia({ reducedMotion: 'reduce' }); await p.locator('.lane-tabs button').nth(1).click() } },
  { name: 'today-agent-unplanned', path: '/today', only: 'desktop', act: (p) => p.locator('.agent-lane .blk', { hasText: 'billing exports' }).click() },
  { name: 'today-agents-focus', path: '/today', only: 'desktop', act: (p) => p.locator('.lane.agents .lane-top').click({ position: { x: 4, y: 4 } }) },
  { name: 'today-agent-working', path: '/today', only: 'desktop', act: (p) => p.locator('.agent-lane .blk.working', { hasText: 'TrafficKnights' }).click() },
  // What waits on you, folded into one row (#183): opened, the merged one has Mark done.
  { name: 'today-agents-review', path: '/today', only: 'desktop', act: (p) => p.locator('.agent-fold .fold-h').click() },
  // Closed for you (#192): what Kept closed today because GitHub says it's done (merged, completed), shown with Undo.
  { name: 'today-closed-for-you', path: '/today', only: 'desktop', act: async (p) => { await p.locator('.agent-fold .fold-h').click(); await p.locator('.closed-you .cy-h').click() } },
  { name: 'today-closed-for-you-phone', path: '/today', only: 'phone', act: async (p) => {
    await p.emulateMedia({ reducedMotion: 'reduce' })
    await p.locator('.lane-tabs button').nth(1).click()
    await p.locator('.closed-you .cy-h').click()
  } },
  { name: 'today-agents-empty', path: '/today?date=2026-12-03', only: 'desktop' },
  { name: 'today-agents-monday', path: '/today?date=2026-11-30', only: 'desktop' },
  // All work (#145): every task by status, with saved filters, search and sort; a row opens the same task card.
  { name: 'all-work', path: '/work' },
  { name: 'all-work-overdue', path: '/work?filter=overdue', only: 'desktop' },
  { name: 'all-work-search', path: '/work', only: 'desktop', act: (p) => p.getByLabel('Search your work').fill('ticket') },
  { name: 'all-work-task', path: '/work', act: (p) => p.getByRole('button', { name: 'Onboard TrafficKnights brands onto the platform' }).filter({ visible: true }).first().click() },
  { name: 'all-work-filters', path: '/work', only: 'phone', act: (p) => p.getByRole('button', { name: 'Filters' }).click() },
  { name: 'all-work-team', path: '/work?who=all&filter=overdue' },
  { name: 'all-work-person', path: '/work?who=p-tom', only: 'desktop' },
  { name: 'all-work-team-task', path: '/work?who=all&task=tm-5' },
  // The morning cleanup: the line in the morning message, the run-through with some picks made, and after saving.
  { name: 'cleanup', path: '/today', act: async (p) => {
    await p.getByRole('button', { name: /^Cleanup:/ }).click()
    const row = (title) => p.locator('.row', { hasText: title })
    await row('Q4 deal sheet').getByRole('button', { name: 'Done' }).click()
    await row('Reach out to Cipher Ads').getByRole('button', { name: 'Still on it' }).click()
    await row('SMS rates').getByRole('button', { name: 'Waiting on someone' }).click()
    await row('payout check').getByRole('button', { name: 'Not relevant' }).click()
    await p.getByRole('dialog').getByRole('button', { name: /^Closed for you/ }).click()
    await p.locator('.list').evaluate((l) => l.scrollTo(0, 0))
  } },
  { name: 'cleanup-task', path: '/today', act: async (p) => {
    await p.getByRole('button', { name: /^Cleanup:/ }).click()
    await p.locator('.row', { hasText: 'Q4 deal sheet' }).getByRole('button', { name: 'Done' }).click()
    await p.getByRole('button', { name: 'Send the Q4 deal sheet to Netrefer' }).click()
  } },
  { name: 'cleanup-saved', path: '/today', act: async (p) => {
    await p.getByRole('button', { name: /^Cleanup:/ }).click()
    await p.locator('.row', { hasText: 'Q4 deal sheet' }).getByRole('button', { name: 'Done' }).click()
    await p.locator('.row', { hasText: 'Cipher Ads' }).getByRole('button', { name: 'Not relevant' }).click()
    await p.getByRole('button', { name: 'Save and replan' }).click()
  } },
  // The task card: added by a chat assistant with a title only, with context, and with its time fields open.
  { name: 'task-no-context', path: '/today', act: (p) => p.getByText('Explore new content ideas').filter({ visible: true }).first().click() },
  { name: 'task-context', path: '/today', act: (p) => p.getByText('Find more SMS deals in the UK').filter({ visible: true }).first().click() },
  // Two coding agents on it: one working, one finished and waiting for review.
  { name: 'task-agents', path: '/today', act: (p) => p.getByText('Onboard TrafficKnights').filter({ visible: true }).first().click() },
  { name: 'task-change', path: '/today', only: 'desktop', act: async (p) => { await p.getByText('Onboard TrafficKnights').filter({ visible: true }).first().click(); await p.getByRole('button', { name: 'Change' }).click() } },
  // Undo (#201): adding a task that pushed other work, putting it back (one old time taken), and a move of a task that had pushed work earlier.
  { name: 'undo-added', path: '/today', act: (p) => addTask(p) },
  { name: 'undo-done', path: '/today', act: async (p) => { await addTask(p); await p.locator('.plan-toast').getByRole('button', { name: 'Undo' }).click() } },
  { name: 'undo-done-he', path: '/today', cookie: 'kept-mock-language=he', act: async (p) => { await addTask(p); await p.locator('.plan-toast .link').click() } },
  { name: 'undo-moved', path: '/today', act: async (p) => {
    await p.getByText('Find more SMS deals in the UK').filter({ visible: true }).first().click()
    await p.getByRole('button', { name: 'Move', exact: true }).filter({ visible: true }).last().click()
    await p.locator('.dlg button[type=submit], .dlg .btn.pri').first().click()
  } },
  { name: 'undo-assigned', path: `/team/${brendon}`, only: 'desktop', act: async (p) => {
    const form = p.locator('form.assign')
    await form.getByRole('textbox').first().fill('Test the signup page on a phone')
    await form.locator('button[type=submit]').click()
    await form.locator('.btn.pri').click()
  } },
  // Live updates (#156): the server says something changed; a task arrives from Gmail and pushes a block later, an agent
  // starts, the message shows in Incoming. Caught mid-way (glow, glide) and once it has landed.
  { name: 'live-landing', path: '/today', keep: true, act: (p) => liveChange(p, 650) },
  { name: 'live-landed', path: '/today', act: (p) => liveChange(p, 2600) },
  { name: 'team-everyone', path: '/team' },
  { name: 'team-one', path: '/team?team=team-support' },
  { name: 'person', path: `/team/${brendon}` },
  { name: 'person-day', path: `/team/${brendon}?view=day` },
  // Past work as a manager sees it (#195): titles, done / started / not started, meetings by title, "Personal · busy".
  { name: 'person-past-day', path: `/team/${brendon}?view=day&date=2026-11-30`, only: 'desktop' },
  { name: 'person-their-time', path: `/team/${brendon}?clock=theirs` },
  { name: 'person-task', path: `/team/${brendon}`, act: (p) => p.locator('.pp .blk', { hasText: 'Find more SMS deals' }).first().click() },
  { name: 'person-group', path: `/team/${brendon}`, act: (p) => p.locator('.pp .blk', { hasText: '9 tasks' }).first().click() },
  { name: 'person-group-open', path: `/team/${brendon}`, act: async (p) => { await p.locator('.pp .blk', { hasText: '9 tasks' }).first().click(); await p.locator('.tgl-item').nth(1).click() } },
  { name: 'person-search', path: `/team/${brendon}`, act: async (p) => { await p.getByPlaceholder('Task title').fill('follow'); await p.getByPlaceholder('Task title').press('Enter') } },
  // Twenty sends its changes as they happen (#163): the webhook Kept registered, and one to add by hand.
  { name: 'twenty-webhook-live', path: '/settings/connector-apps', cookie: 'kept-mock-twenty=live', act: (p) => p.locator('.app-tile[data-key="twenty"]').first().click() },
  { name: 'twenty-webhook-manual', path: '/settings/connector-apps', cookie: 'kept-mock-twenty=manual', act: (p) => p.locator('.app-tile[data-key="twenty"]').first().click() },
  { name: 'notifications', path: '/settings/notifications' },
  { name: 'chatbot', path: '/settings/chatbot' },
  // Connect Claude Code: the one-paste command for agent reporting.
  { name: 'chatbot-agent', path: '/settings/chatbot', act: (p) => p.locator('[data-agent-setup]').click() },
  // Notifications off: the page Kept shows instead of the app, with the desktop app offered on a computer.
  { name: 'push-gate', path: '/today?mockGate=off' },
  { name: 'push-gate-install', path: '/today?mockGate=off', only: 'desktop', act: (p) => p.getByText('How to install').click() },
  { name: 'profile-menu', path: '/today', act: (p) => p.getByRole('button', { name: 'Your account menu' }).click() },
  { name: 'people', path: '/settings/people' },
  // Public holidays (#162, #168): the next 60 days by date across countries; by country (Israel from Hebcal, Ukraine's
  // unticked, days added by hand); the add form.
  { name: 'holidays', path: '/settings/holidays' },
  { name: 'holidays-country', path: '/settings/holidays', act: (p) => p.getByRole('button', { name: 'By country' }).click() },
  { name: 'holidays-add', path: '/settings/holidays', only: 'desktop', act: async (p) => {
    await p.getByRole('button', { name: 'By country' }).click()
    await p.locator('section', { hasText: 'Philippines' }).getByRole('button', { name: 'Add a day' }).click()
  } },
  { name: 'people-invited', path: '/settings/people', act: (p) => invitePerson(p, 'yael@halden.example') },
  // An install without SMTP (the mock's no-smtp.example): the admin gets the link to pass on.
  { name: 'people-no-email', path: '/settings/people', act: (p) => invitePerson(p, 'yael@no-smtp.example') },
  { name: 'welcome', path: '/welcome?user=p-lior&token=mock-invite-token' },
  { name: 'github-app-setup', path: '/settings/connector-apps', act: (p) => p.getByText('GitHub App').filter({ visible: true }).first().click() },
  { name: 'connection-feed', path: '/settings/connector-apps/01a23295-aa8f-7801-8c6a-57af79e8ff01/feed' },
  { name: 'connection-feed-late', path: '/settings/connector-apps/01a23295-aa8f-7801-8c6a-57af79e8ff01/feed', act: (p) => p.locator('.fchip[data-filter="late"]').click() },
].filter((s) => !only || s.name.startsWith(only))

await mkdir(out, { recursive: true })
const server = await createServer({ mode: 'mock', root: new URL('..', import.meta.url).pathname, server: { port: 0 }, logLevel: 'warn' })
await server.listen()
const base = server.resolvedUrls.local[0].replace(/\/$/, '')
const browser = await chromium.launch()
const problems = []

try {
  for (const s of pages) {
    for (const [size, options] of Object.entries(sizes).filter(([size]) => !s.only || s.only === size)) {
      const context = await browser.newContext({ ...options, locale: 'en-GB', timezoneId: 'Asia/Jerusalem' })
      const page = await context.newPage()
      await page.clock.install({ time: new Date(now) })
      await page.addInitScript(fakePush, { endpoint: 'https://push.mock/ui-check', key: vapid })
      const where = `${s.name} (${size})`
      page.on('console', (m) => m.type() === 'error' && problems.push(`${where}: console error: ${m.text()}`))
      page.on('pageerror', (e) => problems.push(`${where}: page error: ${e.message}`))
      page.on('response', (r) => r.headers()['x-kept-mock'] === 'missing' && problems.push(`${where}: no mock for ${r.request().method()} ${new URL(r.url()).pathname}`))
      if (s.cookie) {
        await context.addCookies(s.cookie.split('; ').map((c) => { const [name, value] = c.split('='); return { name, value, url: base } }))
      }
      await page.goto(base + s.path)
      await settle(page)
      if (s.act) {
        await s.act(page)
        // A shot of something in motion is taken as it is, not once it has settled.
        if (!s.keep) await settle(page)
      }
      const sideways = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
      if (sideways > 0) problems.push(`${where}: the page scrolls sideways by ${sideways}px`)
      const file = `${out.replace(/\/$/, '')}/${s.name}-${size}.png`
      await page.screenshot({ path: file, fullPage: true })
      console.log(`saved ${file}`)
      await context.close()
    }
  }
} finally {
  await browser.close()
  await server.close()
}

if (problems.length) {
  console.error(`\n${problems.length} problem(s):\n${problems.map((p) => `- ${p}`).join('\n')}`)
  process.exit(1)
}

/**
 * Runs in the page before Kept: notifications allowed and this browser already subscribed with the mock's key, so the push
 * gate lets it in (headless Chromium has no push service to subscribe to). The endpoint is a device the mock always knows.
 */
function fakePush({ endpoint, key }) {
  const raw = atob(key.replace(/-/g, '+').replace(/_/g, '/') + '='.repeat((4 - (key.length % 4)) % 4))
  const applicationServerKey = Uint8Array.from(raw, (c) => c.charCodeAt(0)).buffer
  const subscription = { endpoint, options: { applicationServerKey }, toJSON: () => ({ endpoint, keys: { p256dh: 'mock', auth: 'mock' } }) }
  const registration = { pushManager: { getSubscription: async () => subscription, subscribe: async () => subscription } }
  Object.defineProperty(Notification, 'permission', { get: () => 'granted' })
  Notification.requestPermission = async () => 'granted'
  Object.defineProperty(navigator, 'serviceWorker', {
    value: { getRegistration: async () => registration, register: async () => registration, ready: Promise.resolve(registration), addEventListener() {}, removeEventListener() {} },
  })
}

/** The mock's world a moment later (src/mock/live.ts), then the event the live stream would send; waits `ms` after it. */
async function liveChange(page, ms) {
  await page.context().addCookies([{ name: 'kept-mock-live', value: '1', url: page.url() }])
  await page.evaluate(() => window.dispatchEvent(new CustomEvent('kept:live', { detail: { topics: ['plan', 'incoming', 'agents'], users: null } })))
  await page.waitForTimeout(ms)
}

/** Adds a task from Today's Add button. */
async function addTask(page) {
  await page.locator('.actions .add').click()
  await page.locator('.dlg input').first().fill('Test the signup page on a phone')
  await page.locator('.dlg .btn.pri').click()
  await page.locator('.plan-toast').waitFor()
}

/** Invites someone from People and teams. */
async function invitePerson(page, email) {
  await page.getByLabel('Name', { exact: true }).fill('Yael Mizrahi')
  await page.getByLabel('Work email').fill(email)
  await page.getByRole('button', { name: 'Send invite', exact: true }).click()
}

/** Waits until nothing is loading and the page height has stopped changing. */
async function settle(page) {
  await page.waitForLoadState('networkidle')
  await page.waitForFunction(() => !document.body.innerText.includes('Loading…'), null, { timeout: 15_000 })
  await page.evaluate(() => document.fonts.ready)
  let last = -1
  for (let same = 0; same < 3; ) {
    await page.waitForTimeout(100)
    const h = await page.evaluate(() => document.documentElement.scrollHeight)
    same = h === last ? same + 1 : 0
    last = h
  }
}
