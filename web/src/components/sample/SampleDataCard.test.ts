import { describe, expect, it } from 'vitest'
import type { SampleStatus } from '../../api/sample'
import { render, text } from '../../test/render'
import SampleDataCard from './SampleDataCard.vue'

const counts = { connections: 0, signals: 0, tasks: 0, meetings: 0, clients: 0, alerts: 0, notifications: 0 }
const off: SampleStatus = { on: false, providers: [], replaced: [], counts }
const on: SampleStatus = { on: true, providers: ['gmail', 'google-calendar', 'slack', 'github', 'twenty'], replaced: [], counts: { ...counts, connections: 5, signals: 12 } }

describe('SampleDataCard', () => {
  it('offers to try Kept with sample data, saying what it does', async () => {
    const t = text(await render(SampleDataCard, { initial: off }))
    expect(t).toContain('Try Kept with sample data')
    expect(t).toContain('timed to your working hours')
    expect(t).toContain('Try with sample data')
    expect(t).not.toContain('Remove sample data')
  })

  it('while on, says so with the Sample badge and offers Today and Remove sample data', async () => {
    const html = await render(SampleDataCard, { initial: on })
    const t = text(html)
    expect(html).toContain('data-on="true"')
    expect(html).toContain('data-sample="true"')
    expect(t).toContain('Sample data is on')
    expect(t).toContain('Remove sample data')
    expect(html).toMatch(/href="\/today"[^>]*>Open Today/)
  })

  it('speaks Hebrew', async () => {
    const t = text(await render(SampleDataCard, { initial: off }, 'he'))
    expect(t).toContain('לנסות עם נתוני דוגמה')
  })
})
