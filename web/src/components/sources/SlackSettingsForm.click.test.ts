import { describe, expect, it } from 'vitest'
import type { SlackSettings } from '../../api/sources'
import { mount, textOf, type TestNode } from '../../test/mount'
import SlackSettingsForm from './SlackSettingsForm.vue'

const set = (n: TestNode, value: string) => {
  ;(n as unknown as { value: string }).value = value
  n.on.input!({ target: n })
}

const settings: SlackSettings = { ignoredChannels: ['#random'], countBots: false, reminders: true, unreadWaitMinutes: 120, readWaitMinutes: 15 }

describe('Slack settings form', () => {
  it('shows the waits first, with their hints, and saves every setting at once', async () => {
    const saved: SlackSettings[] = []
    const m = await mount(SlackSettingsForm, { settings, onSave: (s: SlackSettings) => saved.push(s) })

    const labels = m.find('label').map(textOf)
    expect(labels[0]).toContain('Unread messages wait (minutes)')
    expect(labels[0]).toContain("hasn't opened yet")
    expect(labels[1]).toContain('Read messages wait (minutes)')
    const input = (name: string) => [...m.find('input'), ...m.find('textarea')].find((i) => i.attrs.name === name)!
    expect(input('unreadWaitMinutes').attrs.max).toBe('1440')

    set(input('unreadWaitMinutes'), '180')
    set(input('ignoredChannels'), '#random\n  #off-topic \n')
    m.find('form')[0]!.on.submit!({ preventDefault() {} })
    expect(saved).toEqual([{ ...settings, unreadWaitMinutes: 180, ignoredChannels: ['#random', '#off-topic'] }])
  })

  it("shows the server's error for the waits", async () => {
    const m = await mount(SlackSettingsForm, { settings, errors: { wait: ['Waits are 0 to 1440 minutes.'] } })
    expect(textOf(m.find('label')[1]!)).toContain('Waits are 0 to 1440 minutes.')
  })
})
