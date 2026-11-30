import { describe, expect, it } from 'vitest'
import { allFromEnvironment, appFields, appState, fieldIsSet, hasSaved, type ConnectorAppView } from '../../api/connectorApps'
import { render, text } from '../../test/render'
import ConnectorAppCard from './ConnectorAppCard.vue'

const slack = (over: Partial<ConnectorAppView> = {}): ConnectorAppView => ({
  key: 'slack',
  name: { en: 'Slack app', he: 'אפליקציית Slack' },
  configured: false,
  providers: ['slack'],
  clientId: null,
  hasSecret: false,
  hasSigningSecret: false,
  sources: { clientId: null, clientSecret: null, signingSecret: null },
  redirectUri: 'https://kept.example.com/api/connections/slack/callback',
  eventsUrl: 'https://kept.example.com/api/hooks/slack/events',
  scopes: ['search:read', 'im:history'],
  docs: 'docs/connectors/slack.md',
  consoleUrl: 'https://api.slack.com/apps',
  updatedAt: null,
  ...over,
})

const google = (over: Partial<ConnectorAppView> = {}): ConnectorAppView =>
  slack({ key: 'google', name: { en: 'Google Cloud OAuth client', he: 'לקוח OAuth של Google Cloud' }, providers: ['google-calendar', 'gmail'], hasSigningSecret: null, eventsUrl: null, redirectUri: 'https://kept.example.com/api/connections/google/callback', scopes: ['openid'], ...over })

describe('connector app helpers', () => {
  it('knows the fields, the state and where values come from', () => {
    expect(appFields(slack())).toEqual(['clientId', 'clientSecret', 'signingSecret'])
    expect(appFields(google())).toEqual(['clientId', 'clientSecret'])
    expect(appState(slack())).toBe('missing')
    expect(appState(slack({ clientId: '1.2', sources: { clientId: 'database', clientSecret: null, signingSecret: null } }))).toBe('incomplete')
    expect(appState(slack({ configured: true }))).toBe('ready')
    const env = google({ configured: true, clientId: 'x', hasSecret: true, sources: { clientId: 'environment', clientSecret: 'environment', signingSecret: null } })
    expect(allFromEnvironment(env)).toBe(true)
    expect(hasSaved(env)).toBe(false)
  })
})

const bot = { hasBotToken: false, interactivityUrl: 'https://kept.example.com/api/hooks/slack/interactivity', publicUrl: 'https://kept.example.com', reachable: true, scopes: ['chat:write', 'im:write'] }

describe('the Slack bot token', () => {
  it('is an optional last field of the Slack app only', () => {
    expect(appFields(slack({ bot }))).toEqual(['clientId', 'clientSecret', 'signingSecret', 'botToken'])
    expect(fieldIsSet(slack({ bot }), 'botToken')).toBe(false)
    expect(fieldIsSet(slack({ bot: { ...bot, hasBotToken: true } }), 'botToken')).toBe(true)
  })

  it('shows the interactivity URL, what the bot may do, and a warning when Slack can\'t reach Kept', async () => {
    const ok = text(await render(ConnectorAppCard, { app: slack({ bot }), usedBy: 'Slack' }))
    expect(ok).toContain('https://kept.example.com/api/hooks/slack/interactivity')
    expect(ok).toContain('chat:write, im:write only')
    expect(ok).toContain('never posts in channels or as anyone')
    expect(ok).toContain('Bot token (optional)')
    expect(ok).not.toContain('public https address')

    const local = text(await render(ConnectorAppCard, { app: slack({ bot: { ...bot, reachable: false, publicUrl: 'http://localhost:8080' } }), usedBy: 'Slack' }))
    expect(local).toContain('Slack can only deliver button clicks to a public https address, and Kept is at http://localhost:8080')
  })
})

describe('ConnectorAppCard', () => {
  it('shows a new app with its URLs to copy, the setup steps and scopes, and the form open', async () => {
    const html = await render(ConnectorAppCard, { app: slack(), usedBy: 'Slack' })
    const t = text(html)
    expect(html).toContain('data-state="missing"')
    expect(t).toContain('Not set up')
    expect(t).toContain('For Slack')
    expect(t).toContain('https://kept.example.com/api/connections/slack/callback')
    expect(t).toContain('https://kept.example.com/api/hooks/slack/events')
    expect(t).toContain('OAuth & Permissions')
    expect(t).toContain('search:read')
    expect(html).toContain('href="https://api.slack.com/apps"')
    expect(html).toContain('name="slack-clientId"')
    expect(html).toContain('name="slack-clientSecret"')
    expect(html).toContain('name="slack-signingSecret"')
    expect(t).toContain('Save')
    expect(t).not.toContain('Remove saved keys')
  })

  it('shows a saved app as set up, never a secret, with change and remove', async () => {
    const app = slack({ configured: true, clientId: '111.222', hasSecret: true, hasSigningSecret: true, sources: { clientId: 'database', clientSecret: 'database', signingSecret: 'database' } })
    const html = await render(ConnectorAppCard, { app, usedBy: 'Slack' })
    const t = text(html)
    expect(html).toContain('data-state="ready"')
    expect(html).toMatch(/class="(?:chip ok|ok chip)"/)
    expect(t).toContain('Set up')
    expect(t).toContain('Change')
    expect(t).toContain('Remove saved keys')
    expect(html).not.toContain('name="slack-clientSecret"')
  })

  it('shows fields from the environment read-only, and no form when all come from there', async () => {
    const app = google({ configured: true, clientId: '1-abc.apps.googleusercontent.com', hasSecret: true, sources: { clientId: 'environment', clientSecret: 'environment', signingSecret: null } })
    const html = await render(ConnectorAppCard, { app, usedBy: 'Google Calendar, Gmail' })
    const t = text(html)
    expect(t).toContain('1-abc.apps.googleusercontent.com')
    expect(t).toContain('Set by environment')
    expect(t).toContain("Set on the server's environment. Change it there.")
    expect(html).not.toMatch(/<button[^>]*>\s*Change/)
    expect(html).not.toContain('<form')
  })

  it('offers only the fields the environment leaves open, with the server’s field errors', async () => {
    const app = google({ clientId: 'env-id.apps.googleusercontent.com', sources: { clientId: 'environment', clientSecret: null, signingSecret: null } })
    const html = await render(ConnectorAppCard, { app, usedBy: 'Gmail', errors: { clientSecret: ['Enter the client secret.'] } })
    expect(html).toContain('data-state="incomplete"')
    expect(html).not.toContain('name="google-clientId"')
    expect(text(html)).toContain('Set by environment')
  })

  it('renders in Hebrew', async () => {
    const t = text(await render(ConnectorAppCard, { app: slack(), usedBy: 'Slack' }, 'he'))
    expect(t).toContain('אפליקציית Slack')
    expect(t).toContain('לא מוגדרת')
    expect(t).toContain('כתובת החזרה לרישום')
  })

  it('renders the assist instead of the plain steps: the prefilled Slack link, the values to copy, then the form and Check', async () => {
    const assist = {
      kind: 'manifestLink' as const,
      url: 'https://api.slack.com/apps?new_app=1&manifest_json=%7B%7D',
      steps: [{ en: 'Open Slack and click Create.', he: 'פתחו את Slack.' }],
      values: [{ label: { en: 'Redirect URL', he: 'כתובת הפניה' }, value: 'https://kept.example.com/api/connections/slack/callback' }],
    }
    const html = await render(ConnectorAppCard, { app: slack({ assist }), usedBy: 'Slack' })
    const t = text(html)
    expect(t).toContain("Open Slack with Kept's settings filled in")
    expect(t).toContain('About 2 minutes')
    expect(t).toContain('Open Slack and click Create.')
    expect(html).toContain('aria-label="Copy Redirect URL"')
    expect(t).not.toContain('OAuth & Permissions')
    expect(html).toContain('name="slack-clientSecret"')
    expect(html).toMatch(/<button[^>]*>\s*Check/)
    // A ready app keeps the assist folded away.
    const ready = await render(ConnectorAppCard, { app: slack({ assist, configured: true, clientId: '1.2', hasSecret: true, sources: { clientId: 'database', clientSecret: 'database', signingSecret: null } }), usedBy: 'Slack' })
    expect(ready).toMatch(/<details class="how"[^>]*><summary[^>]*>How to set it up/)
    expect(text(ready)).toContain('Check')
  })
})

