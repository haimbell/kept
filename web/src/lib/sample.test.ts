import { describe, expect, it } from 'vitest'
import { isSampleUrl, removalLines } from './sample'

describe('isSampleUrl', () => {
  it('knows a sample link by its host, and nothing else', () => {
    expect(isSampleUrl('https://sample.kept.invalid/gmail/thread/smp-1')).toBe(true)
    expect(isSampleUrl('https://mail.google.com/mail/u/0/#all/1')).toBe(false)
    expect(isSampleUrl('not a url')).toBe(false)
    expect(isSampleUrl(null)).toBe(false)
  })
})

describe('removalLines', () => {
  it('lists only what there is, in a fixed order', () => {
    expect(removalLines({ connections: 5, signals: 22, tasks: 14, meetings: 0, clients: 20, alerts: 9, notifications: 0 })).toEqual([
      ['sample.counts.connections', 5],
      ['sample.counts.signals', 22],
      ['sample.counts.tasks', 14],
      ['sample.counts.clients', 20],
      ['sample.counts.alerts', 9],
    ])
  })
})
