import { describe, expect, it } from 'vitest'
import type { CurrentUser } from '../api/auth'
import type { SetupProgress } from '../api/setup'
import type { TeamTemplate } from '../api/templates'
import { provider } from '../test/fixtures'
import {
  adminSteps,
  defaultWorkingDays,
  orderedWeek,
  patternDays,
  memberSteps,
  nextStep,
  prefillRecurring,
  hasRecurring,
  toggleRecurring,
  keptConstants,
  previousStep,
  resumeStep,
  setupRedirect,
  setupUnfinished,
  stepsFor,
  suggestedSources,
  teamLook,
} from './setupWizard'

const user = (roles: string[], setup: Partial<SetupProgress> = {}): CurrentUser => ({
  id: 'u-1',
  displayName: 'Dana Levi',
  email: 'dana@example.com',
  language: 'en',
  timeZone: 'Europe/Malta',
  roles,
  org: { id: 'o-1', name: 'Halden', mode: 'organisation' },
  jobRole: null,
  teams: [],
  setup: { step: null, template: null, completedAt: null, ...setup }, mustChangePassword: false,
})
const admin = (setup: Partial<SetupProgress> = {}) => user(['admin', 'manager', 'member'], setup)
const member = (setup: Partial<SetupProgress> = {}) => user(['member'], setup)

const support: TeamTemplate = {
  key: 'support',
  name: 'Support',
  description: 'Tickets and shared inboxes',
  targetMin: 60,
  targetMax: 80,
  targetNote: 'Leave room for spikes.',
  recurring: [
    { title: 'Ticket queue', minHours: 15, maxHours: 25 },
    { title: 'Knowledge base', minHours: 1, maxHours: 3 },
  ],
  constants: [
    { key: 'standup', name: 'Stand-up', durationMinutes: 15, days: ['monday', 'tuesday'], windowStart: '09:30', windowEnd: '10:00' },
    { key: 'lunch', name: 'Lunch', durationMinutes: 45, days: ['monday'], windowStart: null, windowEnd: null },
  ],
  policies: ['first-reply'],
}
const sales: TeamTemplate = { ...support, key: 'sales', name: 'Sales', recurring: [{ title: 'Pipeline review', minHours: 2, maxHours: 4 }], constants: [] }

describe('wizard steps', () => {
  it('gives admins every step and invited members the short version', () => {
    expect(stepsFor(admin())).toEqual(['week', 'connect', 'ai', 'chatbot', 'start'])
    expect(stepsFor(member())).toEqual(['week', 'connect', 'chatbot', 'start'])
    expect(stepsFor(member())).not.toContain('ai')
  })

  it('moves forward and back, and skipping is just the next step', () => {
    expect(nextStep(adminSteps, 'week')).toBe('connect')
    expect(nextStep(adminSteps, 'connect')).toBe('ai')
    expect(nextStep(memberSteps, 'connect')).toBe('chatbot')
    expect(nextStep(adminSteps, 'start')).toBeNull()
    expect(previousStep(adminSteps, 'ai')).toBe('connect')
    expect(previousStep(memberSteps, 'chatbot')).toBe('connect')
    // The account is done; there is no going back to it.
    expect(previousStep(adminSteps, 'week')).toBeNull()
  })

  it('resumes at the saved step, or the first when it has none or it is not theirs', () => {
    expect(resumeStep(admin({ step: 'ai' }))).toBe('ai')
    expect(resumeStep(admin())).toBe('week')
    expect(resumeStep(member({ step: 'ai' }))).toBe('week')
  })
})

describe('router guard', () => {
  const today = { name: 'today' }

  it('sends an unfinished person from Today into the wizard, at their step', () => {
    expect(setupRedirect(admin({ step: 'connect' }), today, false)).toEqual({ name: 'setup-step', params: { step: 'connect' } })
    expect(setupRedirect(member(), today, false)).toEqual({ name: 'setup-step', params: { step: 'week' } })
  })

  it('lets them reach Today after they chose "Finish later" in this page load', () => {
    expect(setupRedirect(admin({ step: 'connect' }), today, true)).toBeNull()
  })

  it('leaves a finished (or skipped) person and every other page alone', () => {
    expect(setupRedirect(admin({ completedAt: '2026-11-29T08:00:00Z' }), today, false)).toBeNull()
    expect(setupRedirect(admin(), { name: 'week' }, false)).toBeNull()
    expect(setupRedirect(admin(), { name: 'settings-consent' }, false)).toBeNull()
    expect(setupRedirect(null, today, false)).toBeNull()
    expect(setupUnfinished(admin({ completedAt: '2026-11-29T08:00:00Z' }))).toBe(false)
  })

  it('keeps people on their own steps', () => {
    expect(setupRedirect(admin(), { name: 'setup-step', params: { step: 'ai' } }, false)).toBeNull()
    expect(setupRedirect(member({ step: 'connect' }), { name: 'setup-step', params: { step: 'ai' } }, false)).toEqual({ name: 'setup-step', params: { step: 'connect' } })
    expect(setupRedirect(admin(), { name: 'setup-step', params: { step: 'nope' } }, false)).toEqual({ name: 'setup-step', params: { step: 'week' } })
    // A finished admin may come back to finish what was skipped.
    expect(setupRedirect(admin({ completedAt: '2026-11-29T08:00:00Z' }), { name: 'setup-step', params: { step: 'connect' } }, false)).toBeNull()
  })
})

describe('team template suggestions', () => {
  it('offers the recurring work to tick instead of filling it in, and ticks every suggested constant', () => {
    expect(prefillRecurring([], null, support)).toEqual([])
    expect(keptConstants(support)).toEqual({ standup: true, lunch: true })
  })

  it('ticking adds the row with its range and note; unticking takes it out', () => {
    const queue = support.recurring[0]!
    const ticked = toggleRecurring([], { ...queue, note: 'The help desk queue' })
    expect(ticked).toEqual([{ title: queue.title, minHours: queue.minHours, maxHours: queue.maxHours, note: 'The help desk queue' }])
    expect(hasRecurring(ticked, queue.title.toUpperCase())).toBe(true)
    expect(toggleRecurring(ticked, queue)).toEqual([])
  })

  it('keeps rows the person typed and drops the previous template’s ticked rows on a switch', () => {
    const typed = [{ title: 'Payroll check', minHours: 1, maxHours: 2 }]
    const first = toggleRecurring(typed, support.recurring[0]!)
    expect(first.map((r) => r.title)).toEqual(['Payroll check', 'Ticket queue'])
    expect(prefillRecurring(first, support, sales).map((r) => r.title)).toEqual(['Payroll check'])
  })
})

describe('Connect gallery', () => {
  const catalog = [
    provider({ provider: 'google-calendar', scope: 'user' }),
    provider({ provider: 'gmail', scope: 'user' }),
    provider({ provider: 'slack', scope: 'user' }),
    provider({ provider: 'gmail-shared', scope: 'org' }),
    provider({ provider: 'twenty', scope: 'org', connect: null }),
    provider({ provider: 'webhook', scope: 'org' }),
  ]
  const keys = (list: { provider: string }[]) => list.map((p) => p.provider)

  it('puts the team’s most useful sources first', () => {
    expect(keys(suggestedSources(catalog, 'support', true))).toEqual(['gmail-shared', 'gmail', 'slack', 'google-calendar', 'twenty'])
    expect(keys(suggestedSources(catalog, 'sales', true)).slice(0, 3)).toEqual(['gmail', 'google-calendar', 'twenty'])
  })

  it('shows members only their own sources, and never webhooks', () => {
    expect(keys(suggestedSources(catalog, 'support', false))).toEqual(['gmail', 'slack', 'google-calendar'])
    expect(keys(suggestedSources(catalog, null, true))).not.toContain('webhook')
  })
})

describe('default working days', () => {
  const sunThu = ['sunday', 'monday', 'tuesday', 'wednesday', 'thursday']
  const monFri = ['monday', 'tuesday', 'wednesday', 'thursday', 'friday']

  it('follow the time zone where it says: Israel works Sunday to Thursday, whatever the browser language', () => {
    expect(defaultWorkingDays('Asia/Jerusalem', ['en-US'])).toEqual(sunThu)
    expect(defaultWorkingDays('Asia/Riyadh')).toEqual(sunThu)
  })

  it('else follow the browser locale through Intl weekInfo', () => {
    expect(defaultWorkingDays('Europe/London', ['he-IL'])).toEqual(sunThu)
    expect(defaultWorkingDays('Europe/London', ['en-GB'])).toEqual(monFri)
  })

  it('fall back to Monday to Friday', () => {
    expect(defaultWorkingDays('Europe/Malta')).toEqual(monFri)
    expect(defaultWorkingDays('Europe/Malta', ['not a locale'])).toEqual(monFri)
  })
})

describe('template constant days on the person\'s own week', () => {
  const sunThu = ['sunday', 'monday', 'tuesday', 'wednesday', 'thursday'] as const
  const monFri = ['monday', 'tuesday', 'wednesday', 'thursday', 'friday'] as const

  it('order a week from the day after its longest break', () => {
    expect(orderedWeek(['thursday', 'sunday', 'monday', 'tuesday', 'wednesday'])).toEqual([...sunThu])
    expect(orderedWeek(['saturday', 'tuesday', 'wednesday', 'thursday', 'friday'])).toEqual(['tuesday', 'wednesday', 'thursday', 'friday', 'saturday'])
    expect(orderedWeek(['monday', 'saturday', 'sunday'])).toEqual(['saturday', 'sunday', 'monday'])
  })

  it('follow the days a Sunday-to-Thursday person picks, as the server adds them', () => {
    expect(patternDays({ picks: null, exceptLast: false }, sunThu)).toEqual([...sunThu])
    expect(patternDays({ picks: [0, 2], exceptLast: false }, sunThu)).toEqual(['sunday', 'tuesday'])
    expect(patternDays({ picks: [-2], exceptLast: false }, sunThu)).toEqual(['wednesday'])
    expect(patternDays({ picks: null, exceptLast: true }, sunThu)).toEqual(['sunday', 'monday', 'tuesday', 'wednesday'])
  })

  it('keep Monday to Friday where it was, and never come back empty', () => {
    expect(patternDays({ picks: [0, 2], exceptLast: false }, monFri)).toEqual(['monday', 'wednesday'])
    expect(patternDays({ picks: [-2], exceptLast: false }, monFri)).toEqual(['thursday'])
    expect(patternDays({ picks: [4], exceptLast: false }, ['monday', 'tuesday'])).toEqual(['monday'])
    expect(patternDays({ picks: null, exceptLast: false }, [])).toEqual([...monFri])
  })
})
