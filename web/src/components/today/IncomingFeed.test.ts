import { beforeEach, describe, expect, it } from 'vitest'
import { setProviders } from '../../composables/useProviders'
import { item, provider } from '../../test/fixtures'
import { render, text } from '../../test/render'
import IncomingFeed from './IncomingFeed.vue'

const zone = 'Asia/Jerusalem'
const now = new Date('2026-12-03T08:40:00Z')

beforeEach(() => setProviders([provider()]))

describe('IncomingFeed', () => {
  it('shows each item’s source chip with its deep link, what intake did, why, and the one-tap corrections', async () => {
    const html = await render(IncomingFeed, { items: [item()], timeZone: zone, now })
    const t = text(html)
    expect(html).toContain('href="https://mail.google.com/mail/u/0/#inbox/x"')
    expect(html).toContain('rel="noopener noreferrer"')
    expect(t).toContain('Gmail')
    expect(t).toContain('Confirm the seat count with Adèle')
    expect(t).toContain('Planned at 11:30 · Adèle needs the final seat count before Friday')
    expect(t).toMatch(/Not relevant\s+Not now\s+Wrong/)
  })

  it('offers only Wrong on an ignored item, nothing on busy time, and says what the person already chose', async () => {
    const t = text(await render(IncomingFeed, {
      items: [
        item({ id: 'a', outcome: 'ignored', work: null, reason: 'Automated sender' }),
        item({ id: 'b', provider: 'google-calendar', outcome: 'calendar', work: null, title: 'Client call' }),
        item({ id: 'c', feedback: 'notNow' }),
      ],
      timeZone: zone,
      now,
    }))
    expect(t).toContain('Ignored · Automated sender')
    expect(t).toContain('On your calendar as busy time')
    expect(t).toContain('You said: not now')
    expect(t.match(/Wrong/g)).toHaveLength(1)
    expect(t).not.toContain('Not relevant')
    // A provider the catalog doesn't know still gets a readable chip.
    expect(t).toContain('Google calendar')
  })

  it('shows the effect of the last action and the done-in-source choice', async () => {
    const t = text(await render(IncomingFeed, { items: [item({ suggestDone: true })], timeZone: zone, now, effects: { 'i-1': 'deferred' } }))
    expect(t).toContain('Looks done in Gmail.')
    expect(t).toContain('Mark done')
    expect(t).toContain('Keep open')
    expect(t).toContain('Moved to when there is room')
  })

  it('says when nothing came in yet', async () => {
    expect(text(await render(IncomingFeed, { items: [], timeZone: zone, now }))).toContain('Nothing came in yet today')
  })
})
