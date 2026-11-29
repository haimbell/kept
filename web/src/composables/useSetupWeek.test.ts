import { nextTick } from 'vue'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import type { SetupWeek } from '../api/setup'
import type { TeamTemplate, Templates } from '../api/templates'

const { templatesApi, setupApi, memberApi } = vi.hoisted(() => ({
  templatesApi: { list: vi.fn(), applyTeam: vi.fn(), addConstant: vi.fn() },
  setupApi: { week: vi.fn(), saveWeek: vi.fn(), team: vi.fn(), saveTeam: vi.fn() },
  memberApi: { constants: vi.fn() },
}))
vi.mock('../api/templates', () => ({ templatesApi }))
vi.mock('../api/setup', () => ({ setupApi }))
vi.mock('../api/member', () => ({ memberApi }))

const { useSetupWeek } = await import('./useSetupWeek')

const support: TeamTemplate = {
  key: 'support',
  name: 'Support',
  description: 'Tickets and shared inboxes',
  targetMin: 60,
  targetMax: 80,
  targetNote: '',
  recurring: [{ title: 'Ticket queue', minHours: 15, maxHours: 25 }],
  constants: [
    { key: 'standup', name: 'Stand-up', durationMinutes: 15, days: ['monday'], windowStart: '09:30', windowEnd: '10:00' },
    { key: 'lunch', name: 'Lunch', durationMinutes: 45, days: ['monday'], windowStart: null, windowEnd: null },
    { key: 'handover', name: 'Handover', durationMinutes: 15, days: ['friday'], windowStart: null, windowEnd: null },
  ],
  policies: ['first-reply'],
}
const engineering: TeamTemplate = { ...support, key: 'engineering', name: 'Engineering', recurring: [{ title: 'Code review', minHours: 3, maxHours: 5 }], constants: [], policies: [] }
const templates: Templates = { policies: [], teams: [support, engineering], constants: support.constants }
const week: SetupWeek = { days: ['sunday', 'monday'], start: '08:00', end: '16:00', timeZone: 'Asia/Jerusalem', language: 'he', recurring: [{ title: 'Payroll', minHours: 1, maxHours: 2 }] }

beforeEach(() => {
  vi.resetAllMocks()
  templatesApi.list.mockResolvedValue(templates)
  templatesApi.applyTeam.mockResolvedValue(undefined)
  templatesApi.addConstant.mockImplementation(async (key: string) => support.constants.find((c) => c.key === key))
  setupApi.week.mockResolvedValue(week)
  setupApi.saveWeek.mockResolvedValue(undefined)
  setupApi.team.mockResolvedValue({ team: null })
  setupApi.saveTeam.mockImplementation(async (body: { name: string | null }) => ({ id: 't1', name: body.name ?? 'Support' }))
  memberApi.constants.mockResolvedValue({ mine: [{ id: 'c1', name: 'Lunch', days: ['monday'], durationMinutes: 45, windowStart: null, windowEnd: null, managerSees: 'busy' }], team: [] })
})

describe('Your team & week', () => {
  it('loads the saved week and, for an admin, the team templates', async () => {
    const w = useSetupWeek({ admin: true })
    await w.load()
    expect(w.form.days).toEqual(['sunday', 'monday'])
    expect(w.form.timeZone).toBe('Asia/Jerusalem')
    expect(w.teams.value.map((t) => t.key)).toEqual(['support', 'engineering'])
  })

  it('picking a template offers its recurring work to tick (adding none by itself) and ticks its constants', async () => {
    const w = useSetupWeek({ admin: true })
    await w.load()
    w.pick('support')
    expect(w.form.recurring.map((r) => r.title)).toEqual(['Payroll'])
    expect(w.kept.value).toEqual({ standup: true, lunch: true, handover: true })
    w.toggleSuggestion(support.recurring[0]!)
    expect(w.ticked('ticket queue')).toBe(true)
    expect(w.form.recurring.map((r) => r.title)).toEqual(['Payroll', 'Ticket queue'])

    w.pick(null)
    expect(w.form.recurring.map((r) => r.title)).toEqual(['Payroll'])
    expect(w.team.value).toBeNull()
  })

  it('in an organisation, saving puts the week, makes the admin\'s own team from the template and adds each kept constant not already there', async () => {
    const w = useSetupWeek({ admin: true })
    await w.load()
    w.pick('support')
    w.toggleSuggestion(support.recurring[0]!)
    expect(w.teamName.value).toBe('Support')
    w.kept.value.handover = false

    expect(await w.save()).toBe(true)
    expect(setupApi.saveWeek).toHaveBeenCalledWith(expect.objectContaining({ days: ['sunday', 'monday'], recurring: [week.recurring[0], { ...support.recurring[0], note: null }] }))
    expect(setupApi.saveTeam).toHaveBeenCalledWith({ template: 'support', name: 'Support', policies: true })
    // The organisation's own range is left alone.
    expect(templatesApi.applyTeam).not.toHaveBeenCalled()
    // Lunch is already one of theirs, handover was unticked: only the stand-up is added.
    expect(templatesApi.addConstant.mock.calls).toEqual([['standup']])
  })

  it('leaves the policies out when unticked', async () => {
    const w = useSetupWeek({ admin: true })
    await w.load()
    w.pick('support')
    w.addPolicies.value = false
    await w.save()
    expect(setupApi.saveTeam).toHaveBeenCalledWith({ template: 'support', name: 'Support', policies: false })
  })

  it('solo, the template sets the organisation\'s range and no team is made', async () => {
    const w = useSetupWeek({ admin: true, solo: true })
    await w.load()
    expect(setupApi.team).not.toHaveBeenCalled()
    w.pick('support')
    expect(await w.save()).toBe(true)
    expect(templatesApi.applyTeam).toHaveBeenCalledWith('support', { recurring: false, policies: true })
    expect(setupApi.saveTeam).not.toHaveBeenCalled()
  })

  it('the team name follows the template until the admin types their own', async () => {
    const w = useSetupWeek({ admin: true })
    await w.load()
    w.pick('support')
    w.pick('engineering')
    expect(w.teamName.value).toBe('Engineering')
    w.teamName.value = '  Platform '
    w.pick('support')
    expect(w.teamName.value).toBe('  Platform ')
    await w.save()
    expect(setupApi.saveTeam).toHaveBeenCalledWith({ template: 'support', name: 'Platform', policies: true })
    expect(w.teamName.value).toBe('Platform')
  })

  it('back on the step, the team setup made keeps its name', async () => {
    setupApi.team.mockResolvedValue({ team: { id: 't1', name: 'Tier 2' } })
    const w = useSetupWeek({ admin: true })
    await w.load('support')
    expect(w.teamName.value).toBe('Tier 2')
  })

  it('a taken team name shows on the name field and stops there', async () => {
    const { ApiError } = await import('../api/http')
    setupApi.saveTeam.mockRejectedValue(new ApiError(400, { name: ['A team with that name exists.'] }))
    const w = useSetupWeek({ admin: true })
    await w.load()
    w.pick('support')
    expect(await w.save()).toBe(false)
    expect(w.errors.value.teamName).toEqual(['A team with that name exists.'])
    expect(templatesApi.addConstant).not.toHaveBeenCalled()
  })

  it('resumes with the saved template chosen, without filling the rows twice', async () => {
    const w = useSetupWeek({ admin: true })
    await w.load('support')
    expect(w.team.value?.key).toBe('support')
    expect(w.form.recurring.map((r) => r.title)).toEqual(['Payroll'])
  })

  it('a member gets no template picker, and saving only puts the week', async () => {
    const w = useSetupWeek({ admin: false })
    await w.load()
    expect(templatesApi.list).not.toHaveBeenCalled()
    expect(await w.save()).toBe(true)
    expect(setupApi.saveWeek).toHaveBeenCalled()
    expect(templatesApi.applyTeam).not.toHaveBeenCalled()
    expect(setupApi.team).not.toHaveBeenCalled()
    expect(setupApi.saveTeam).not.toHaveBeenCalled()
  })

  it('without the templates API the picker is simply empty', async () => {
    templatesApi.list.mockRejectedValue(new Error('404'))
    const w = useSetupWeek({ admin: true })
    await w.load()
    expect(w.teams.value).toEqual([])
  })

  it('a refused week shows the field errors and stops there', async () => {
    const { ApiError } = await import('../api/http')
    setupApi.saveWeek.mockRejectedValue(new ApiError(400, { days: ['Pick at least one working day.'] }))
    const w = useSetupWeek({ admin: true })
    await w.load()
    w.pick('support')
    expect(await w.save()).toBe(false)
    expect(w.errors.value.days).toEqual(['Pick at least one working day.'])
    expect(templatesApi.applyTeam).not.toHaveBeenCalled()
    expect(setupApi.saveTeam).not.toHaveBeenCalled()
  })

  it('until the person saves their own, the days follow the time zone, also when it changes, until a day is ticked', async () => {
    setupApi.week.mockResolvedValue({ ...week, days: ['monday', 'tuesday', 'wednesday', 'thursday', 'friday'], isDefault: true })
    const w = useSetupWeek({ admin: false, languages: ['en-GB'] })
    await w.load()
    expect(w.form.days).toEqual(['sunday', 'monday', 'tuesday', 'wednesday', 'thursday'])

    w.form.timeZone = 'Europe/Malta'
    await nextTick()
    expect(w.form.days).toEqual(['monday', 'tuesday', 'wednesday', 'thursday', 'friday'])

    w.toggle('friday')
    w.form.timeZone = 'Asia/Jerusalem'
    await nextTick()
    expect(w.form.days).toEqual(['monday', 'tuesday', 'wednesday', 'thursday'])
    expect(await w.save()).toBe(true)
    expect(setupApi.saveWeek).toHaveBeenCalledWith(expect.not.objectContaining({ isDefault: expect.anything() }))
  })

  it('keeps saved days as they are, whatever the time zone', async () => {
    setupApi.week.mockResolvedValue({ ...week, days: ['monday', 'tuesday'], isDefault: false })
    const w = useSetupWeek({ admin: false, languages: ['he-IL'] })
    await w.load()
    w.form.timeZone = 'Europe/Malta'
    await nextTick()
    expect(w.form.days).toEqual(['monday', 'tuesday'])
  })
})
