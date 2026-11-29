import { reactive, ref } from 'vue'
import { ApiError } from '../api/http'
import { memberApi } from '../api/member'
import { setupApi, type SetupWeek } from '../api/setup'
import { templatesApi, type TeamTemplate } from '../api/templates'
import { keptConstants, prefillRecurring } from '../lib/setupWizard'

/**
 * "Your team & week": the person's working days and hours, time zone, language and main recurring work, plus (for
 * an admin) the team template. Picking a template pre-fills the recurring work and offers its constants as ticks.
 * Saving = PUT /api/setup/week, then apply the template (its policies, as drafts, if kept ticked) and add each kept
 * constant the person doesn't have yet. Without the templates API (an older server) the picker just isn't shown.
 */
export function useSetupWeek(options: { admin: boolean }) {
  const form = reactive<SetupWeek>({
    days: ['monday', 'tuesday', 'wednesday', 'thursday', 'friday'],
    start: '09:00',
    end: '17:00',
    timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone,
    language: 'en',
    recurring: [],
  })
  const teams = ref<TeamTemplate[]>([])
  const team = ref<TeamTemplate | null>(null)
  const kept = ref<Record<string, boolean>>({})
  const addPolicies = ref(true)
  const errors = ref<Record<string, string[]>>({})
  const loaded = ref(false)

  async function load(savedTemplate: string | null = null) {
    const [week, templates] = await Promise.all([
      setupApi.week().catch(() => null),
      options.admin ? templatesApi.list().catch(() => null) : Promise.resolve(null),
    ])
    if (week) Object.assign(form, week, { recurring: week.recurring.map((r) => ({ ...r })) })
    teams.value = templates?.teams ?? []
    const saved = savedTemplate ? (teams.value.find((t) => t.key === savedTemplate) ?? null) : null
    if (saved) {
      // Back on this step: the saved recurring work already holds the template's rows; just show the choice.
      team.value = saved
      kept.value = keptConstants(saved)
    }
    loaded.value = true
  }

  /** Picks a team template (or none) and pre-fills from it. */
  function pick(key: string | null) {
    const next = key ? (teams.value.find((t) => t.key === key) ?? null) : null
    if (next && next.key !== team.value?.key) {
      form.recurring = prefillRecurring(form.recurring, team.value, next)
      kept.value = keptConstants(next)
    } else if (!next && team.value) {
      form.recurring = prefillRecurring(form.recurring, team.value, { ...team.value, recurring: [] })
      kept.value = {}
    }
    team.value = next
  }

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
    // Recurring work went in with the week (as edited); the template brings its targets and, if kept, its policies.
    await templatesApi.applyTeam(chosen.key, { recurring: false, policies: addPolicies.value })
    const keys = chosen.constants.filter((c) => kept.value[c.key]).map((c) => c.key)
    if (keys.length) {
      const have = new Set((await memberApi.constants().catch(() => ({ mine: [] }))).mine.map((c) => c.name.trim().toLowerCase()))
      for (const c of chosen.constants.filter((x) => keys.includes(x.key) && !have.has(x.name.trim().toLowerCase()))) {
        await templatesApi.addConstant(c.key)
      }
    }
    return true
  }

  return { form, teams, team, kept, addPolicies, errors, loaded, load, pick, addRow, removeRow, save }
}
