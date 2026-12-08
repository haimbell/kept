import { describe, expect, it } from 'vitest'
import type { AppAssist as Assist } from '../../api/sources'
import { mount, type TestNode } from '../../test/mount'
import AppAssist from './AppAssist.vue'

const github: Assist = { kind: 'manifestPost', startPath: '/api/connector-apps/github/manifest/start', url: null, steps: [], values: [] }

describe('Creating the GitHub app under an organisation', () => {
  it('sends the organisation along, since a private app installs only on its owner', async () => {
    const m = await mount(AppAssist, { assist: github, provider: 'GitHub' })
    const go = () => m.find('a', 'go')[0]!
    expect(go().attrs.href).toBe('/api/connector-apps/github/manifest/start')

    const input = m.find('input')[0]! as TestNode & { value: string }
    input.value = ' @routy-app '
    input.on.input?.({ target: input })
    await Promise.resolve()
    expect(go().attrs.href).toBe('/api/connector-apps/github/manifest/start?org=routy-app')
    m.unmount()
  })

  it('has no organisation field for the other kinds', async () => {
    const m = await mount(AppAssist, { assist: { kind: 'guided', url: 'https://console.cloud.google.com', steps: [], values: [] }, provider: 'Google Cloud' })
    expect(m.find('input')).toHaveLength(0)
    m.unmount()
  })
})
