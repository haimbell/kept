// Screenshots of the seed-demo org for the README and the guides, written to docs/screenshots/.
// Run by scripts/screenshots.sh, which seeds an empty database on the demo clock and starts the app; see that file.
//   node scripts/screenshots.mjs <base url> <demo password> [name filter]
// The browser clock is pinned to the server's Demo:Now, so every run gives the same pictures.
import { mkdir } from 'node:fs/promises'
import { chromium, devices } from 'playwright'
import sharp from 'sharp'

const [base = 'http://localhost:5180', password, only] = process.argv.slice(2)
if (!password) throw new Error('usage: node scripts/screenshots.mjs <base url> <demo password> [name filter]')
const now = process.env.DEMO_NOW ?? '2026-12-03T08:30:00Z'
const out = new URL('../../docs/screenshots/', import.meta.url).pathname
await mkdir(out, { recursive: true })

const sizes = {
  desktop: { viewport: { width: 1440, height: 900 }, deviceScaleFactor: 2 },
  phone: { ...devices['iPhone 13'] },
}

/**
 * Each shot: who is signed in, the page, what to do there, and which sizes. `full` captures the whole page; otherwise
 * the first screen, which is what a reader sees first.
 */
const shots = [
  { name: 'today', as: 'maya', path: '/today' },
  { name: 'today-task', as: 'maya', path: '/today', act: openFirstTask },
  { name: 'today-week', as: 'maya', path: '/today?view=week' },
  { name: 'today-actual', as: 'maya', path: '/today/actual' },
  { name: 'today-add', as: 'maya', path: '/today', act: (p) => p.locator('button.add').click() },
  { name: 'needs-attention', as: 'dana', path: '/today?attention=all' },
  { name: 'work', as: 'maya', path: '/work' },
  { name: 'search', as: 'maya', path: '/search', act: async (p) => { await p.keyboard.type('pricing'); await p.waitForTimeout(600) } },
  { name: 'team', as: 'dana', path: '/team', full: true },
  { name: 'person', as: 'dana', path: '/team', act: openFirstPerson, full: true },
  { name: 'settings-constants', as: 'maya', path: '/settings/constants', full: true },
  { name: 'settings-connections', as: 'maya', path: '/settings/connections', full: true },
  { name: 'settings-chatbot', as: 'maya', path: '/settings/chatbot', full: true },
  { name: 'admin-policies', as: 'dana', path: '/settings/policies', full: true },
  { name: 'admin-clients', as: 'dana', path: '/settings/clients', full: true },
  { name: 'admin-targets', as: 'dana', path: '/settings/targets', full: true },
  { name: 'admin-ai-spend', as: 'dana', path: '/settings/ai-spend', full: true },
].filter((s) => !only || s.name.startsWith(only))

async function openFirstTask(page) {
  const phone = (page.viewportSize()?.width ?? 0) <= 720
  await page.locator(phone ? '.phone button.ev.deadline, .phone button.ev.focus' : '.wide button.blk.deadline, .wide button.blk.focus').first().click()
}

async function openFirstPerson(page) {
  await page.locator('a[href^="/team/"]').first().click()
  await page.waitForURL(/\/team\/./)
}

/** Waits until the page is done: no requests, nothing still "Loading…", fonts loaded, and its height unchanged for a moment. */
async function settle(page) {
  await page.waitForLoadState('networkidle').catch((e) => { throw new Error(`the network didn't go quiet; waiting on: ${page.stuck?.()}`, { cause: e }) })
  await page.waitForFunction(() => !document.body.innerText.includes('Loading…'), null, { timeout: 120_000 })
  await page.evaluate(() => document.fonts.ready)
  let last = -1
  for (let same = 0; same < 3; ) {
    await page.waitForTimeout(150)
    const height = await page.evaluate(() => document.documentElement.scrollHeight)
    same = height === last ? same + 1 : 0
    last = height
  }
  await page.waitForLoadState('networkidle')
}

const browser = await chromium.launch()
let failed = 0
for (const [size, options] of Object.entries(sizes)) {
  for (const who of ['maya', 'dana']) {
    const context = await browser.newContext({ ...options, timezoneId: 'Asia/Jerusalem', locale: 'en-GB' })
    // Generous: on a busy machine a first plan can wait a minute for CPU, and a timeout would only make the run flaky.
    context.setDefaultTimeout(120_000)
    const page = await context.newPage()
    await page.clock.setFixedTime(new Date(now))
    page.on('pageerror', (e) => { failed++; console.error(`page error (${size}, ${who}): ${e.message}`) })
    // What the page still waits for, named when a load times out.
    const pending = new Set()
    page.on('request', (r) => pending.add(r))
    page.on('requestfinished', (r) => pending.delete(r))
    page.on('requestfailed', (r) => pending.delete(r))
    const stuck = () => [...pending].map((r) => `${r.method()} ${r.url()}`).join(', ') || 'no requests'
    page.stuck = stuck
    let signIn
    for (let attempt = 0; attempt < 5 && !signIn?.ok(); attempt++) {
      if (attempt) await new Promise((r) => setTimeout(r, 1000))
      signIn = await page.request.post(`${base}/api/auth/login`, { data: { email: `${who}@halden.example`, password } })
    }
    if (!signIn.ok()) throw new Error(`signing in as ${who} failed: ${signIn.status()} ${await signIn.text()}`)
    // Kept holds every page until notifications can reach this device, and a headless browser can't subscribe to web
    // push. Pair as the desktop app does instead (lib/desktop.ts): a device on the server, announced before the page loads.
    const paired = await page.request.post(`${base}/api/desktop/devices`, { data: { label: 'Screenshots', replaces: null } })
    if (!paired.ok()) throw new Error(`pairing a device for ${who} failed: ${paired.status()} ${await paired.text()}`)
    const { endpoint } = await paired.json()
    await context.addInitScript((endpoint) => {
      window.keptDesktop = { version: 'screenshots', platform: 'screenshots', ready: Promise.resolve({ endpoint }) }
    }, endpoint)

    for (const shot of shots.filter((s) => s.as === who)) {
      await page.goto(base + shot.path).catch((e) => { throw new Error(`${shot.name} (${size}) didn't load; waiting on: ${stuck()}`, { cause: e }) })
      await settle(page)
      if (shot.act) await shot.act(page)
      await settle(page)
      // A page wider than the screen is a layout bug: fail the run instead of shipping the picture.
      const [scroll, width] = await page.evaluate(() => [document.documentElement.scrollWidth, document.documentElement.clientWidth])
      if (scroll > width) { failed++; console.error(`${shot.name} (${size}) is ${scroll}px wide on a ${width}px screen`) }
      const png = await page.screenshot({ fullPage: !!shot.full, animations: 'disabled', caret: 'hide' })
      // A palette PNG: flat UI colours survive it, and the repo keeps a third of the size.
      await sharp(png).png({ palette: true, quality: 90, effort: 10, compressionLevel: 9 }).toFile(`${out}${shot.name}-${size}.png`)
      console.log(`${shot.name}-${size}.png`)
    }
    await context.close()
  }
}
await browser.close()
process.exit(failed ? 1 : 0)
