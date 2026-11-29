import { beforeEach, describe, expect, it } from 'vitest'
import type { CurrentUser } from '../../api/auth'
import { setProviders } from '../../composables/useProviders'
import { provider } from '../../test/fixtures'
import { render, text } from '../../test/render'
import ConnectStep from './ConnectStep.vue'
import SetupNudge from './SetupNudge.vue'
import StepIndicator from './StepIndicator.vue'

const user = (completedAt: string | null, step: CurrentUser['setup']['step'] = 'connect'): CurrentUser => ({
  id: 'u-1', displayName: 'Dana', email: 'dana@example.com', language: 'en', timeZone: 'Europe/Malta', roles: ['admin'],
  org: { id: 'o', name: 'Halden', mode: 'organisation' }, jobRole: null, teams: [], setup: { step, template: null, completedAt }, mustChangePassword: false,
})

describe('StepIndicator', () => {
  it('marks the steps before the current one done, the current one on, in order', async () => {
    const html = await render(StepIndicator, { steps: ['account', 'week', 'connect', 'ai', 'chatbot', 'start'], current: 'connect' })
    expect(text(html)).toBe('✓ Account ✓ Your team & week 3 Connect 4 AI 5 Your chatbot 6 Start')
    expect(html).toMatch(/class="done st" data-step="account"/)
    expect(html).toMatch(/class="on st" data-step="connect" aria-current="step"/)
  })

  it('calls the week step "Your week" for a member, in Hebrew too', async () => {
    expect(text(await render(StepIndicator, { steps: ['account', 'week'], current: 'week', member: true }))).toContain('Your week')
    expect(text(await render(StepIndicator, { steps: ['account', 'week'], current: 'week', member: true }, 'he'))).toContain('השבוע שלך')
  })
})

describe('Connect step', () => {
  beforeEach(() =>
    setProviders([
      provider({ provider: 'gmail', name: { en: 'Gmail', he: 'Gmail' }, needsConsent: true }),
      provider({ provider: 'google-calendar', name: { en: 'Google Calendar', he: 'Google Calendar' }, needsConsent: false, icon: 'calendar' }),
      provider({ provider: 'slack', name: { en: 'Slack', he: 'Slack' }, needsConsent: true, app: 'slack', appConfigured: false }),
    ], [{ key: 'slack', name: { en: 'Slack app', he: 'אפליקציית Slack' }, configured: false, docs: 'docs/slack.md', providers: ['slack'] }]))

  it('sends consent sources through the consent screen with the wizard as returnTo', async () => {
    const html = await render(ConnectStep, { admin: true, teamName: 'Support', template: 'support' })
    expect(html).toContain('provider=gmail')
    expect(html).toContain('returnTo=/setup/connect')
    expect(text(html)).toContain('The most useful sources for Support first')
    expect(text(html)).toContain('Review and connect')
    expect(text(html)).toContain('Connect')
  })

  it('offers an admin to set up a missing app inline, and tells a member to ask', async () => {
    const admin = await render(ConnectStep, { admin: true, teamName: null, template: null })
    expect(admin).toContain('aria-label="Set up Slack app"')
    expect(text(admin)).toContain('Slack Read-only · client threads only Set up')
    expect(text(admin)).not.toContain('Set up Slack app')
    const member = await render(ConnectStep, { admin: false, teamName: null, template: null })
    expect(text(member)).toContain('Your admin sets up the Slack app first.')
    expect(member).not.toContain('Set up Slack app')
  })

  it('shows the same brand marks as Connections, and names the source on each short button', async () => {
    const html = await render(ConnectStep, { admin: true, teamName: null, template: null })
    for (const brand of ['gmail', 'google-calendar', 'slack']) expect(html).toContain(`data-brand="${brand}"`)
    expect(html).toContain('aria-label="Connect Google Calendar"')
    expect(html).toContain('aria-label="Review and connect Gmail"')
    const he = await render(ConnectStep, { admin: true, teamName: null, template: null }, 'he')
    expect(he).toContain('aria-label="הגדרה של אפליקציית Slack"')
    expect(text(he)).toContain('הגדרה')
  })
})

describe('Today’s setup nudge', () => {
  it('links back into the wizard at the saved step while setup is unfinished', async () => {
    const html = await render(SetupNudge, { user: user(null, 'ai') })
    expect(text(html)).toContain('Continue setup')
    expect(html).toContain('href="/setup/ai"')
  })

  it('is gone once setup is finished or skipped', async () => {
    expect(text(await render(SetupNudge, { user: user('2026-11-29T08:00:00Z') }))).toBe('')
  })
})
