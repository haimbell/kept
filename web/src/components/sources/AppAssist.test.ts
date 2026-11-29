import { describe, expect, it } from 'vitest'
import type { AppAssist as Assist } from '../../api/sources'
import { l } from '../../test/fixtures'
import { render, text } from '../../test/render'
import AppAssist from './AppAssist.vue'

const manifest = 'https://api.slack.com/apps?new_app=1&manifest_json=%7B%22display_information%22%3A%7B%7D%7D'
const slack: Assist = {
  kind: 'manifestLink',
  url: manifest,
  startPath: null,
  steps: [l('Open Slack with Kept’s settings filled in.'), l('Copy the Client ID into the form below.')],
  values: [
    { label: l('Redirect URL'), value: 'https://kept.example.com/api/connections/slack/callback' },
    { label: l('User token scopes'), value: 'search:read, im:history' },
  ],
}

describe('AppAssist', () => {
  it('renders Slack’s manifest link as the big primary action, with the time, the steps and each value to copy', async () => {
    const html = await render(AppAssist, { assist: slack, provider: 'Slack' })
    const t = text(html)
    expect(html).toContain('data-kind="manifestLink"')
    expect(html).toMatch(new RegExp(`<a class="btn pri lg go" href="${manifest.replace(/[?&]/g, (c) => (c === '&' ? '&amp;' : '\\?'))}"[^>]*target="_blank"`))
    expect(t).toContain("Open Slack with Kept's settings filled in")
    expect(t).toContain('About 2 minutes')
    expect(html.match(/<li/g)).toHaveLength(2)
    expect(t).toContain('https://kept.example.com/api/connections/slack/callback')
    expect(html).toContain('aria-label="Copy Redirect URL"')
    expect(html).toContain('data-copy="https://kept.example.com/api/connections/slack/callback"')
    expect(html).toContain('aria-label="Copy User token scopes"')
    expect(t).toContain('Then paste the keys here')
  })

  it('links the URLs inside guided steps', async () => {
    const google: Assist = { kind: 'guided', url: 'https://console.cloud.google.com/projectcreate', steps: [l('Enable the Gmail API: https://console.cloud.google.com/apis/library/gmail.googleapis.com')], values: [] }
    const html = await render(AppAssist, { assist: google, provider: 'Google Cloud' })
    expect(text(html)).toContain('Start in Google Cloud')
    expect(text(html)).toContain('About 5 minutes')
    expect(html).toMatch(/<a href="https:\/\/console.cloud.google.com\/apis\/library\/gmail.googleapis.com" target="_blank"/)
  })

  it('renders manifestPost as one button to Kept’s start endpoint, in the same tab', async () => {
    const github: Assist = { kind: 'manifestPost', startPath: '/api/connector-apps/github/manifest', url: null, steps: [], values: [] }
    const html = await render(AppAssist, { assist: github, provider: 'GitHub' })
    expect(text(html)).toContain('Create the GitHub app')
    expect(text(html)).toContain('About 1 minute')
    expect(html).toContain('href="/api/connector-apps/github/manifest"')
    expect(html).not.toContain('target="_blank"')
  })

  it('renders in Hebrew', async () => {
    const t = text(await render(AppAssist, { assist: slack, provider: 'Slack' }, 'he'))
    expect(t).toContain('בערך 2 דקות')
    expect(t).toContain('Redirect URL (he)')
  })
})
