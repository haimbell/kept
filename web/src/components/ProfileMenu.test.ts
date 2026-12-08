import { afterEach, describe, expect, it } from 'vitest'
import type { CurrentUser } from '../api/auth'
import { currentUser } from '../session'
import { render, text } from '../test/render'
import AppNav from './AppNav.vue'
import ProfileMenu from './ProfileMenu.vue'

const user = (roles: string[], over: Partial<CurrentUser> = {}): CurrentUser => ({
  id: 'u', displayName: 'Haim Bell', email: 'haim@halden.example', language: 'en', timeZone: 'Asia/Jerusalem', roles,
  org: { id: 'o', name: 'Halden', mode: 'organisation' }, jobRole: 'Support engineer', teams: [{ id: 't', name: 'Support', isManager: roles.includes('manager') }],
  setup: { step: null, template: null, completedAt: '2026-11-01T00:00:00Z' }, mustChangePassword: false, ...over,
})

afterEach(() => (currentUser.value = null))

describe('ProfileMenu', () => {
  it('is a closed menu button with the person’s initials', async () => {
    currentUser.value = user(['member'])
    const html = await render(ProfileMenu, {})
    expect(html).toMatch(/<button[^>]*class="avatar"[^>]*aria-haspopup="menu"[^>]*aria-expanded="false"/)
    expect(html).toContain('aria-label="Your account menu"')
    expect(html).toContain('>HB<')
    expect(html).toMatch(/class="pop" style="display:none;"/)
  })

  it('gives a member the header, My settings and Sign out, but no Admin', async () => {
    currentUser.value = user(['member'])
    const html = await render(ProfileMenu, {})
    const t = text(html)
    expect(t).toContain('Haim Bell Support engineer · Support')
    expect(t).toMatch(/My settings Hours and working days Constants My connections My chatbot Notifications Language Change password Sign out/)
    expect(t).not.toContain('Policies')
    expect(html).not.toContain('href="/settings-policies"')
    expect(html.match(/role="menuitem"/g)).toHaveLength(8)
    expect(html).toContain('href="/settings-hours"')
    expect(html).toContain('href="/password?next=/today"')
  })

  it('adds the Admin section for admins', async () => {
    currentUser.value = user(['admin'])
    const t = text(await render(ProfileMenu, {}))
    expect(t).toContain('Haim Bell Admin · Support')
    expect(t).toMatch(/Language Admin People and teams Policies Clients Connector apps AI and spend Capacity targets Company week Public holidays Reminders Change password Sign out/)
  })

  it('speaks Hebrew', async () => {
    currentUser.value = user(['admin'])
    const t = text(await render(ProfileMenu, {}, 'he'))
    expect(t).toContain('ההגדרות שלי')
    expect(t).toContain('שעות וימי עבודה')
    expect(t).toContain('ניהול')
    expect(t).toContain('שינוי סיסמה')
    expect(t).toContain('התנתקות')
  })
})

describe('AppNav', () => {
  it('shows Today (current), All work and search to everyone, Team only to managers', async () => {
    currentUser.value = user(['member'])
    const member = await render(AppNav, {})
    expect(member).toMatch(/<a aria-current="page" href="\/today" class="[^"]*\bon">Today<\/a>/)
    expect(member).toMatch(/href="\/work"[^>]*>All work<\/a>/)
    expect(text(member)).not.toContain('Team')
    expect(member).toContain('placeholder="Search work, people, clients"')

    currentUser.value = user(['manager'])
    expect(await render(AppNav, {})).toMatch(/href="\/team"[^>]*>Team<\/a>/)
  })
})
