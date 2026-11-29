import { reactive, ref, watch } from 'vue'
import { ApiError } from '../api/http'
import { memberApi, type Weekday } from '../api/member'
import { setupApi, type SetupWeek } from '../api/setup'
import { templatesApi, type TeamTemplate } from '../api/templates'
import { defaultWorkingDays, hasRecurring, keptConstants, prefillRecurring, toggleRecurring } from '../lib/setupWizard'
import type { RecurringRange } from '../api/setup'

/**
 * "Your team & week": the person's working days and hours, time zone, language and main recurring work, plus (for
 * an admin) the team template. Picking a template offers its recurring work and its constants as ticks.
 * Saving = PUT /api/setup/week, then the template: in an organisation it becomes the admin's own team (PUT
 * /api/setup/team: the team, named as typed, with the template's range and, if kept ticked, its policies as drafts;
 * saving again updates the same team); solo, it sets the organisation's range. Then each kept constant the person
 * doesn't have yet is added. Without the templates API (an older server) the picker just isn't shown.
 * Until the person has saved their own days, the days follow the time zone and locale (Asia/Jerusalem → Sunday to
 * Thursday), also when they change the time zone, until they tick a day themselves.
 */
const order: Weekday[] = ['sunday', 'monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday']

export function useSetupWeek(options: { admin: boolean; solo?: boolean; languages?: readonly string[] }) {
  const languages = options.languages ?? (typeof navigator === 'undefined' ? [] : navigator.languages ?? [navigator.language])
  const timeZone = Intl.DateTimeFormat().resolvedOptions().timeZone
  const form = reactive<SetupWeek>({
    days: defaultWorkingDays(timeZone, languages),
    start: '09:00',
    end: '17:00',
    timeZone,
    language: 'en',
    recurring: [],
  })
  const teams = ref<TeamTemplate[]>([])
  const team = ref<TeamTemplate | null>(null)
  const kept = ref<Record<string, boolean>>({})
  const addPolicies = ref(true)
  /** The admin's own team's name (an organisation only); follows the template's until they type their own. */
  const teamName = ref('')
  const errors = ref<Record<string, string[]>>({})
  const loaded = ref(false)
  /** The days are a guess (nothing saved, none ticked yet), so they follow the time zone. */
  let guessing = true
  watch(() => form.timeZone, (zone) => {
    if (guessing) form.days = defaultWorkingDays(zone, languages)
  })

  async function load(savedTemplate: string | null = null) {
    const [week, templates, made] = await Promise.all([
      setupApi.week().catch(() => null),
      options.admin ? templatesApi.list().catch(() => null) : Promise.resolve(null),
      options.admin && !options.solo ? setupApi.team().catch(() => null) : Promise.resolve(null),
    ])
    if (week) {
      const { isDefault, ...saved } = week
      guessing = isDefault === true
      Object.assign(form, saved, { recurring: saved.recurring.map((r) => ({ ...r })) })
      if (guessing) form.days = defaultWorkingDays(form.timeZone, languages)
    }
    teams.value = templates?.teams ?? []
    const saved = savedTemplate ? (teams.value.find((t) => t.key === savedTemplate) ?? null) : null
    if (saved) {
      // Back on this step: the saved recurring work already holds the template's rows; just show the choice.
      team.value = saved
      kept.value = keptConstants(saved)
      teamName.value = made?.team?.name ?? saved.name
    }
    loaded.value = true
  }

  /** Picks a team template (or none) and pre-fills from it. */
  function pick(key: string | null) {
    const next = key ? (teams.value.find((t) => t.key === key) ?? null) : null
    if (next && next.key !== team.value?.key) {
      form.recurring = prefillRecurring(form.recurring, team.value, next)
      kept.value = keptConstants(next)
      if (!teamName.value.trim() || teamName.value.trim() === team.value?.name) teamName.value = next.name
    } else if (!next && team.value) {
      form.recurring = prefillRecurring(form.recurring, team.value, { ...team.value, recurring: [] })
      kept.value = {}
    }
    team.value = next
  }

  /** Ticks or unticks a working day; from then on the days are the person's own, not a guess. */
  function toggle(day: Weekday) {
    guessing = false
    form.days = form.days.includes(day) ? form.days.filter((d) => d !== day) : order.filter((d) => d === day || form.days.includes(d))
  }

  /** Ticks or unticks one of the template's recurring suggestions. */
  function toggleSuggestion(suggestion: RecurringRange) {
    form.recurring = toggleRecurring(form.recurring, suggestion)
  }
  const ticked = (title: string) => hasRecurring(form.recurring, title)

  function addRow() {
    if (form.recurring.length < 10) form.recurring.push({ title: '', minHours: 1, maxHours: 2 })
  }

  function removeRow(index: number) {
    form.recurring.splice(index, 1)
  }

  /** Saves the step; true when everything went through. */
  async function save(): Promise<boolean> {
    errors.value = {}
    try {
      await setupApi.saveWeek({ ...form, recurring: form.recurring.filter((r) => r.title.trim()) })
    } catch (e) {
      if (e instanceof ApiError && e.status === 400) {
        errors.value = e.fieldErrors
        return false
      }
      throw e
    }
    const chosen = team.value
    if (!chosen) return true
    // Recurring work went in with the week (as edited); the template brings its range and, if kept, its policies.
    if (options.solo) {
      await templatesApi.applyTeam(chosen.key, { recurring: false, policies: addPolicies.value })
    } else {
      try {
        const made = await setupApi.saveTeam({ template: chosen.key, name: teamName.value.trim() || null, policies: addPolicies.value })
        teamName.value = made.name
      } catch (e) {
        if (e instanceof ApiError && e.status === 400) {
          errors.value = { teamName: e.fieldErrors.name ?? e.fieldErrors.template ?? [] }
          return false
        }
        throw e
      }
    }
    const keys = chosen.constants.filter((c) => kept.value[c.key]).map((c) => c.key)
    if (keys.length) {
      const have = new Set((await memberApi.constants().catch(() => ({ mine: [] }))).mine.map((c) => c.name.trim().toLowerCase()))
      for (const c of chosen.constants.filter((x) => keys.includes(x.key) && !have.has(x.name.trim().toLowerCase()))) {
        await templatesApi.addConstant(c.key)
      }
    }
    return true
  }

  return { form, teams, team, kept, addPolicies, teamName, errors, loaded, load, pick, toggle, addRow, removeRow, save, toggleSuggestion, ticked }
}
