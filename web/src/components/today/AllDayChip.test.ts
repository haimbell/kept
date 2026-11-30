import { describe, expect, it } from 'vitest'
import { allDayEvent } from '../../test/fixtures'
import { render, text } from '../../test/render'
import AllDayChip from './AllDayChip.vue'
import AllDayEvents from './AllDayEvents.vue'

describe('AllDayChip', () => {
  it('is a closed menu button with the title and "Blocks the day", drawn as a warn chip, for out of office', async () => {
    const html = await render(AllDayChip, { event: allDayEvent() })
    expect(html).toMatch(/<button class="warn chip ad-chip"[^>]*aria-haspopup="menu"[^>]*aria-expanded="false"/)
    expect(text(html)).toMatch(/^Out of office · Blocks the day/)
    const id = html.match(/aria-controls="([^"]+)"/)![1]
    expect(html).toMatch(new RegExp(`id="${id}"[^>]*role="menu"[^>]*aria-label="Does Out of office block your day\\?"[^>]*style="display:none;"`))
  })

  it('is a plain chip saying "Doesn\'t block" for a note', async () => {
    const html = await render(AllDayChip, { event: allDayEvent({ title: 'Birthday: Dana', kind: 'note' }) })
    expect(html).toMatch(/class="chip ad-chip"/)
    expect(text(html)).toMatch(/^Birthday: Dana · Doesn't block/)
  })

  it('checks the current choice, out of the tab order, and offers the calendar\'s setting only once overridden', async () => {
    const html = await render(AllDayChip, { event: allDayEvent({ kind: 'note' }) })
    expect(html.match(/role="menuitemradio" tabindex="-1" aria-checked="(true|false)"/g)).toEqual([
      'role="menuitemradio" tabindex="-1" aria-checked="false"',
      'role="menuitemradio" tabindex="-1" aria-checked="true"',
    ])
    expect(text(html)).not.toContain("Use my calendar's setting")

    const overridden = await render(AllDayChip, { event: allDayEvent({ kind: 'note', blocksOverride: false }) })
    expect(text(overridden)).toMatch(/Blocks my day Doesn't block Use my calendar's setting$/)
    expect(overridden.match(/role="menuitem"/g)).toHaveLength(1)
  })

  it('speaks Hebrew', async () => {
    const t = text(await render(AllDayChip, { event: allDayEvent({ title: 'חופשה', blocksOverride: true }) }, 'he'))
    expect(t).toContain('חוסם את היום')
    expect(t).toContain('חוסם לי את היום')
    expect(t).toContain('לפי ההגדרה ביומן שלי')
  })
})

describe('AllDayEvents', () => {
  it('lists only all-day events under an "All day" label, blocking ones first', async () => {
    const events = [
      allDayEvent({ id: 'n1', title: 'Birthday: Dana', kind: 'note' }),
      allDayEvent({ id: 'm1', title: 'Standup', allDay: false, kind: 'meeting' }),
      allDayEvent({ id: 'l1', title: 'Out of office' }),
    ]
    const html = await render(AllDayEvents, { day: { events } })
    expect(html).toMatch(/role="group" aria-label="All day"/)
    expect(text(html)).toMatch(/^All day Out of office · Blocks the day .* Birthday: Dana · Doesn't block/)
    expect(text(html)).not.toContain('Standup')
  })

  it('renders nothing without all-day events, and no visible label when compact', async () => {
    expect(text(await render(AllDayEvents, { day: { events: [] } }))).toBe('')
    expect(text(await render(AllDayEvents, { day: { events: [allDayEvent()] }, compact: true }))).toMatch(/^Out of office/)
  })
})
