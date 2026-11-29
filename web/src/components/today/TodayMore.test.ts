import { describe, expect, it } from 'vitest'
import { render, text } from '../../test/render'
import TodayMore from './TodayMore.vue'

describe('TodayMore', () => {
  it('is a closed menu button labelled More', async () => {
    const html = await render(TodayMore, { actual: false, canRead: true })
    expect(html).toMatch(/<button[^>]*class="btn sm more-btn"[^>]*aria-label="More for this day"[^>]*aria-haspopup="menu"[^>]*aria-expanded="false"/)
    expect(html).toMatch(/aria-controls="(more-[^"]+-menu)"/)
    const id = html.match(/aria-controls="([^"]+)"/)![1]
    expect(html).toMatch(new RegExp(`id="${id}"[^>]*role="menu"[^>]*style="display:none;"`))
  })

  it('holds Actual time (off), Read aloud and Ask your chatbot, each out of the tab order', async () => {
    const html = await render(TodayMore, { actual: false, canRead: true, date: '2026-11-30' })
    expect(text(html)).toMatch(/More Actual time Read aloud Ask your chatbot/)
    expect(html).toMatch(/<a href="\/today-actual\?date=2026-11-30" class="mi" role="menuitemcheckbox" tabindex="-1" aria-checked="false"/)
    expect(html.match(/role="menuitem"/g)).toHaveLength(2)
    expect(html).toContain('href="/settings-chatbot"')
    expect(html.match(/tabindex="-1"/g)).toHaveLength(3)
  })

  it('checks Actual time when it is on, and the item goes back to the planned day', async () => {
    const html = await render(TodayMore, { actual: true, canRead: true })
    expect(html).toMatch(/href="\/today" class="[^"]*\bmi" role="menuitemcheckbox" tabindex="-1" aria-checked="true"/)
  })

  it('leaves out Read aloud where speech is unavailable', async () => {
    const html = await render(TodayMore, { actual: false, canRead: false })
    expect(text(html)).not.toContain('Read aloud')
    expect(html.match(/role="menuitem"/g)).toHaveLength(1)
  })

  it('speaks Hebrew', async () => {
    const t = text(await render(TodayMore, { actual: false, canRead: true }, 'he'))
    expect(t).toContain('עוד')
    expect(t).toContain('זמן בפועל')
    expect(t).toContain('הקראת היום')
  })
})
