<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiError } from '../../api/http'
import { teamApi, type TargetScope, type Targets } from '../../api/team'
import { isAdmin } from '../../api/auth'
import { templatesApi, type ApplyTeamTemplate, type TeamTemplate } from '../../api/templates'
import TeamAdmin from '../../components/team/TeamAdmin.vue'
import TeamTemplates from '../../components/templates/TeamTemplates.vue'
import { rangeBar } from '../../lib/load'
import { currentUser } from '../../session'

/**
 * Capacity targets (design: Targets): the healthy load range at org, team, role and person level, most specific
 * winning, with who inherits what. Team templates show each kind of team's recommended range and why, and apply one
 * per team. Below it, the minimal team admin: teams, managers, members, job roles.
 */
const { t, locale } = useI18n()
const data = ref<Targets | null>(null)
const error = ref('')

async function load() {
  error.value = ''
  try {
    data.value = await teamApi.targets()
  } catch {
    error.value = t('targets.error')
  }
}
onMounted(load)

// ---- Team templates ----
const teamTemplates = ref<TeamTemplate[]>([])
const applying = ref(false)
const applied = ref<{ text: string; bad: boolean } | null>(null)
onMounted(async () => {
  teamTemplates.value = (await templatesApi.list(locale.value).catch(() => null))?.teams ?? []
})
async function applyTemplate(key: string, body: ApplyTeamTemplate, label: string) {
  applying.value = true
  applied.value = null
  try {
    await templatesApi.applyTeam(key, body, locale.value)
    const name = teamTemplates.value.find((x) => x.key === key)?.name ?? key
    applied.value = { text: t('templates.targets.applied', { template: name, team: label }), bad: false }
    await load()
  } catch {
    applied.value = { text: t('templates.targets.failed'), bad: true }
  } finally {
    applying.value = false
  }
}

const shortDate = (date: string) => new Intl.DateTimeFormat(locale.value, { day: 'numeric', month: 'short', timeZone: 'UTC' }).format(new Date(`${date}T00:00:00Z`))
const band = (min: number, max: number) => rangeBar(null, { minPercent: min, maxPercent: max }).band!

/** Rows in the design's order: org, teams, roles, people with their own range, then people who inherit. */
interface Row {
  key: string
  id: string | null
  scope: TargetScope
  name: string
  sub: string
  min: number | null
  max: number | null
  until: string | null
  note: string | null
  canEdit: boolean
  inherits?: string
  userId?: string
}
const rows = computed<Row[]>(() => {
  const d = data.value
  if (!d) return []
  const list = (names: string[]) => names.join(', ')
  const own: Row[] = d.targets.map((x) => ({
    key: x.id,
    id: x.id,
    scope: x.scope,
    name: x.appliesTo,
    sub:
      x.scope === 'organisation' ? t('targets.everyone')
      : x.scope === 'team' ? (x.people.length ? t('targets.teamPeople', { names: list(x.people) }) : t('targets.teamEmpty'))
      : x.scope === 'role' ? (x.people.length ? t('targets.rolePeople', { names: list(x.people) }) : t('targets.roleEmpty'))
      : [t('targets.personSub'), x.note, x.until ? t('targets.until', { date: shortDate(x.until) }) : null].filter(Boolean).join(' · '),
    min: x.minPercent,
    max: x.maxPercent,
    until: x.until,
    note: x.note,
    canEdit: x.canEdit,
  }))
  const inheriting: Row[] = d.inheriting.map((p) => ({
    key: `p:${p.userId}`,
    id: null,
    scope: 'person',
    name: p.name,
    sub: [t('targets.personSub'), p.jobRole].filter(Boolean).join(' · '),
    min: null,
    max: null,
    until: null,
    note: null,
    canEdit: p.canSet,
    inherits: p.range
      ? t('targets.inherits', { min: p.range.minPercent, max: p.range.maxPercent, label: p.range.from === 'person' ? t('targets.level.person') : p.range.fromLabel })
      : t('targets.inheritsNothing'),
    userId: p.userId,
  }))
  return [...own, ...inheriting]
})

// Inline edit of one row (or "Set" on someone who inherits).
const editing = ref<string | null>(null)
const form = reactive({ min: 50, max: 80, until: '', note: '' })
const formError = ref('')

function edit(row: Row) {
  editing.value = row.key
  formError.value = ''
  const fallback = data.value?.inheriting.find((p) => p.userId === row.userId)?.range
  form.min = row.min ?? fallback?.minPercent ?? 50
  form.max = row.max ?? fallback?.maxPercent ?? 80
  form.until = row.until ?? ''
  form.note = row.note ?? ''
}

const valid = (min: number, max: number) => Number.isInteger(min) && Number.isInteger(max) && min >= 0 && max <= 150 && min <= max

async function save(row: Row) {
  if (!valid(form.min, form.max)) {
    formError.value = t('targets.invalid')
    return
  }
  try {
    const body = { minPercent: form.min, maxPercent: form.max, until: form.until || null, note: form.note || null }
    if (row.id) await teamApi.updateTarget(row.id, body)
    else await teamApi.createTarget({ scope: 'person', userId: row.userId, ...body })
    editing.value = null
    await load()
  } catch (e) {
    formError.value = e instanceof ApiError && e.status === 409 ? t('targets.exists') : t('targets.invalid')
  }
}

async function remove(row: Row) {
  if (!row.id) return
  await teamApi.deleteTarget(row.id)
  editing.value = null
  await load()
}

// Add a range at any level.
const adding = reactive({ scope: 'team' as TargetScope, teamId: '', role: '', userId: '', min: 55, max: 80, until: '', note: '' })
const addError = ref('')
const hasOrg = computed(() => data.value?.targets.some((x) => x.scope === 'organisation') ?? false)

async function add() {
  addError.value = ''
  if (!valid(adding.min, adding.max)) {
    addError.value = t('targets.invalid')
    return
  }
  try {
    await teamApi.createTarget({
      scope: adding.scope,
      teamId: adding.scope === 'team' ? adding.teamId : undefined,
      role: adding.scope === 'role' ? adding.role : undefined,
      userId: adding.scope === 'person' ? adding.userId : undefined,
      minPercent: adding.min,
      maxPercent: adding.max,
      until: adding.until || null,
      note: adding.note || null,
    })
    adding.teamId = adding.role = adding.userId = adding.until = adding.note = ''
    await load()
  } catch (e) {
    addError.value = e instanceof ApiError && e.status === 409 ? t('targets.exists') : t('targets.invalid')
  }
}

const people = computed(() => data.value?.inheriting.map((p) => ({ id: p.userId, name: p.name })) ?? [])
</script>

<template>
  <div class="page-targets">
    <div class="card explain">
      <div class="head">
        <h2>{{ t('targets.expected') }}</h2>
        <span class="s">{{ t('targets.expectedHint') }}</span>
      </div>
      <div class="def">
        <div class="band under"><b>{{ t('targets.under') }}</b>{{ t('targets.underText') }}</div>
        <div class="band in"><b>{{ t('targets.inRange') }}</b>{{ t('targets.inRangeText') }}</div>
        <div class="band over"><b>{{ t('targets.over') }}</b>{{ t('targets.overText') }}</div>
      </div>
      <div class="s">{{ t('targets.averageHint') }}</div>
    </div>

    <p v-if="error" class="error" role="alert">{{ error }} <button class="link" type="button" @click="load">{{ t('common.retry') }}</button></p>
    <p v-else-if="!data" class="muted">{{ t('common.loading') }}</p>

    <p v-if="data && !data.targets.length" class="banner">{{ t('templates.targets.noRanges') }}</p>
    <section v-if="data" class="card tablecard" :aria-label="t('targets.table.label')">
      <table class="tbl">
        <thead>
          <tr><th>{{ t('targets.table.appliesTo') }}</th><th>{{ t('targets.table.level') }}</th><th>{{ t('targets.table.range') }}</th><th></th><th></th></tr>
        </thead>
        <tbody>
          <template v-for="row in rows" :key="row.key">
            <tr>
              <td><b>{{ row.name }}</b><div class="s">{{ row.sub }}</div></td>
              <td><span class="lvl">{{ t(`targets.level.${row.scope}`) }}</span></td>
              <td v-if="row.min !== null && row.max !== null">
                <div class="rng"><div class="ok" :style="band(row.min, row.max)"></div></div>
                <div class="ticks"><span>0%</span><span>50</span><span>100%</span></div>
              </td>
              <td v-else class="inh">{{ row.inherits }}</td>
              <td class="pct">{{ row.min !== null ? `${row.min}–${row.max}%` : '' }}</td>
              <td>
                <button v-if="row.canEdit && editing !== row.key" class="btn sm" type="button" @click="edit(row)">{{ row.id ? t('targets.edit') : t('targets.set') }}</button>
              </td>
            </tr>
            <tr v-if="editing === row.key" class="editrow">
              <td colspan="5">
                <form class="editform" @submit.prevent="save(row)">
                  <label class="field">{{ t('targets.min') }}<input v-model.number="form.min" type="number" min="0" max="150" required /></label>
                  <label class="field">{{ t('targets.max') }}<input v-model.number="form.max" type="number" min="0" max="150" required /></label>
                  <label v-if="row.scope !== 'organisation'" class="field">{{ t('targets.untilField') }}<input v-model="form.until" type="date" /></label>
                  <label class="field">{{ t('targets.note') }}<input v-model="form.note" maxlength="300" :placeholder="t('targets.notePlaceholder')" /></label>
                  <div class="acts">
                    <button class="btn sm pri" type="submit">{{ t('targets.save') }}</button>
                    <button class="btn sm" type="button" @click="editing = null">{{ t('targets.cancel') }}</button>
                    <button v-if="row.id" class="btn sm" type="button" @click="remove(row)">{{ t('targets.remove') }}</button>
                  </div>
                  <p v-if="formError" class="error" role="alert">{{ formError }}</p>
                </form>
              </td>
            </tr>
          </template>
        </tbody>
      </table>
    </section>

    <section v-if="data" class="card">
      <p class="ch">{{ t('targets.add') }}</p>
      <form class="editform" @submit.prevent="add">
        <label class="field">
          {{ t('targets.table.level') }}
          <select v-model="adding.scope">
            <option v-if="!hasOrg" value="organisation">{{ t('targets.level.organisation') }}</option>
            <option value="team">{{ t('targets.level.team') }}</option>
            <option value="role">{{ t('targets.level.role') }}</option>
            <option value="person">{{ t('targets.level.person') }}</option>
          </select>
        </label>
        <label v-if="adding.scope === 'team'" class="field">
          {{ t('targets.addFor') }}
          <select v-model="adding.teamId" required>
            <option value="" disabled>{{ t('targets.pickTeam') }}</option>
            <option v-for="x in data.teams" :key="x.id" :value="x.id">{{ x.name }}</option>
          </select>
        </label>
        <label v-if="adding.scope === 'role'" class="field">
          {{ t('targets.pickRole') }}
          <input v-model="adding.role" list="kept-roles" maxlength="100" required :placeholder="t('targets.admin.jobRolePlaceholder')" />
          <datalist id="kept-roles"><option v-for="r in data.roles" :key="r" :value="r"></option></datalist>
        </label>
        <label v-if="adding.scope === 'person'" class="field">
          {{ t('targets.addFor') }}
          <select v-model="adding.userId" required>
            <option value="" disabled>{{ t('targets.pickPerson') }}</option>
            <option v-for="p in people" :key="p.id" :value="p.id">{{ p.name }}</option>
          </select>
        </label>
        <label class="field">{{ t('targets.min') }}<input v-model.number="adding.min" type="number" min="0" max="150" required /></label>
        <label class="field">{{ t('targets.max') }}<input v-model.number="adding.max" type="number" min="0" max="150" required /></label>
        <label v-if="adding.scope === 'person' || adding.scope === 'role'" class="field">{{ t('targets.untilField') }}<input v-model="adding.until" type="date" /></label>
        <label class="field">{{ t('targets.note') }}<input v-model="adding.note" maxlength="300" :placeholder="t('targets.notePlaceholder')" /></label>
        <div class="acts"><button class="btn pri" type="submit">{{ t('targets.add') }}</button></div>
        <p v-if="addError" class="error" role="alert">{{ addError }}</p>
      </form>
    </section>

    <p v-if="applied" class="banner" :class="{ bad: applied.bad }" role="status">{{ applied.text }}</p>
    <TeamTemplates v-if="data && teamTemplates.length" :templates="teamTemplates" :teams="data.teams" :can-org="isAdmin(currentUser)" :busy="applying" @apply="applyTemplate" />

    <div class="s">{{ t('targets.footer') }}</div>

    <TeamAdmin @changed="load" />
  </div>
</template>

<style scoped>
.page-targets { display: flex; flex-direction: column; gap: 16px; max-inline-size: 1040px; }
.explain { display: flex; flex-direction: column; gap: 14px; padding: 20px; }
.head { display: flex; flex-wrap: wrap; gap: 12px; align-items: baseline; }
.head h2 { margin: 0; font-size: 18px; }
.def { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 12px; }
.band { border-radius: 10px; padding: 12px 14px; font-size: 13px; display: flex; flex-direction: column; gap: 2px; }
.band b { font-size: 14px; }
.band.under { background: #eef2ff; color: #312e81; }
.band.in { background: #f0fdf4; color: #14532d; }
.band.over { background: #fff7ed; color: #7c2d12; }
.s { font-size: 12.5px; }
.tablecard { position: relative; padding: 8px 8px 4px; overflow-x: auto; }
.tbl { inline-size: 100%; border-collapse: collapse; min-inline-size: 760px; }
.tbl th { text-align: start; font-size: 12px; font-weight: 600; color: var(--muted); padding: 10px 12px; border-block-end: 1px solid var(--line); white-space: nowrap; }
.tbl td { padding: 14px 12px; border-block-end: 1px solid var(--line-soft); vertical-align: middle; }
.lvl { display: inline-flex; align-items: center; block-size: 22px; padding-inline: 8px; border-radius: 999px; font-size: 12px; font-weight: 500; background: var(--line-soft); color: var(--ink-2); }
.rng { position: relative; block-size: 12px; border-radius: 6px; background: var(--line-soft); min-inline-size: 220px; }
.rng .ok { position: absolute; inset-block: 0; background: #bbf7d0; border: 1px solid #16a34a; border-radius: 6px; box-sizing: border-box; }
.ticks { display: flex; justify-content: space-between; font-size: 11.5px; color: var(--faint); margin-block-start: 4px; min-inline-size: 220px; }
.inh { color: var(--faint); font-size: 12.5px; }
.pct { font-weight: 600; white-space: nowrap; }
.editrow td { background: #fafafa; }
.editform { display: flex; flex-wrap: wrap; gap: 12px; align-items: flex-end; }
.editform .field { flex: 1 1 140px; }
.editform .field input, .editform .field select { block-size: 36px; }
.acts { display: flex; flex-wrap: wrap; gap: 8px; }
.editform .error { flex-basis: 100%; margin: 0; font-size: 13px; }
@media (max-width: 720px) {
  .def { grid-template-columns: minmax(0, 1fr); }
}
</style>
