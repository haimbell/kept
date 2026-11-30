import { describe, expect, it } from 'vitest'
import { mount, textOf } from '../../test/mount'
import OwnReminderLevel from './OwnReminderLevel.vue'

describe('OwnReminderLevel', () => {
  it("shows a shipped level by its translated name, what it does, and that the manager sets it", async () => {
    const m = await mount(OwnReminderLevel, { level: { key: 'firm', name: null, intervalMinutes: 60, atBlockEnd: true, bySlack: false } })
    const text = textOf(m.root)
    expect(text).toContain("Reminders for work you're given")
    expect(text).toContain('Firm')
    expect(m.find('li').map(textOf)).toEqual(['Every 1 hr', 'Also when one of your blocks ends', 'Not by Slack'])
    expect(text).toContain('Set by your manager.')
    // Read-only: nothing to change here.
    expect(m.find('button')).toEqual([])
    expect(m.find('input')).toEqual([])
    expect(m.find('select')).toEqual([])
  })

  it("uses the admin's name for a level they added", async () => {
    const m = await mount(OwnReminderLevel, { level: { key: null, name: 'Sales floor', intervalMinutes: 45, atBlockEnd: false, bySlack: true } })
    expect(textOf(m.root)).toContain('Sales floor')
    expect(m.find('li').map(textOf)).toEqual(['Every 45 min', 'Not when your blocks end', 'Also by Slack DM'])
  })
})
