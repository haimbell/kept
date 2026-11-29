<script setup lang="ts">
import { computed, nextTick, onMounted, reactive, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute } from 'vue-router'
import { ApiError } from '../../api/http'
import ConstantEditor, { type ConstantForm } from '../../components/member/ConstantEditor.vue'
import { templateForTeam, templatesApi, type ConstantTemplate, type TeamTemplate } from '../../api/templates'
import ConstantSuggestions from '../../components/templates/ConstantSuggestions.vue'
import { currentUser } from '../../session'
import { daysText as daysOf, hhmm, roomText as roomOf } from '../../lib/constants'
import { memberApi, weekdays, type ConstantFields, type ConstantView, type ConstantVisibility, type ItemDetails, type RecurringView, type TeamConstantView, type Weekday } from '../../api/member'
import ItemNotes from '../../components/member/ItemNotes.vue'
import { formatMinutes } from '../../lib/time'

/**
 * Constants (design: Constants): time you keep for yourself. Kept keeps room and plans around it, never says when
 * or how long to take it, and records nothing about when one was set or changed. You choose what your manager
 * sees; known constants set for your team are listed read-only. Suggestions (everyone's, and the usual ones for your
 * team's kind of work) add one in a tap; they only ever offer. ?edit=<id> opens that constant's editor (Today's
 * constant panel links here). A day you skip one on (from Today) shows on its row, with a way to keep it after all.
 */
const { t, locale } = useI18n()
const route = useRoute()
const mine = ref<ConstantView[]>([])
const team = ref<TeamConstantView[]>([])
const failed = ref(false)
const loaded = ref(false)
const error = ref<string | null>(null)

async function load() {
  try {
    const result = await memberApi.constants()
    mine.value = result.mine
    team.value = result.team
    failed.value = false
  } catch {
    failed.value = true
  } finally {
    loaded.value = true
  }
}
onMounted(async () => {
  await load()
  const id = typeof route.query.edit === 'string' ? route.query.edit : null
  const c = id ? mine.value.find((x) => x.id === id) : undefined
  if (!c) return
  startEdit(c)
  await nextTick()
  const editor = document.getElementById('constant-edit')
  editor?.scrollIntoView?.({ block: 'center' })
  editor?.querySelector<HTMLInputElement>('input')?.focus()
})

// ---- Suggestions ----
const suggestions = ref<ConstantTemplate[]>([])
const teamTemplates = ref<TeamTemplate[]>([])
const suggesting = ref<string | null>(null)
onMounted(async () => {
  try {
    const catalog = await templatesApi.list(locale.value)
    suggestions.value = catalog.constants
    teamTemplates.value = catalog.teams
  } catch {
    // Suggestions are a convenience; the screen works without them.
  }
})
/** For each of my teams that looks like a known kind of team: its suggestions not already in the everyone row. */
const teamSuggestions = computed(() =>
  (currentUser.value?.teams ?? []).flatMap((team) => {
    const tpl = templateForTeam(team.name, teamTemplates.value)
    const extra = tpl?.constants.filter((c) => !suggestions.value.some((s) => s.key === c.key)) ?? []
    return tpl && extra.length ? [{ team: team.name, suggestions: extra }] : []
  }),
)
const mineNames = computed(() => mine.value.map((c) => c.name))
async function addSuggestion(key: string) {
  suggesting.value = key
  error.value = null
  try {
    await templatesApi.addConstant(key, locale.value)
    await load()
  } catch {
    error.value = t('templates.constants.failed')
  } finally {
    suggesting.value = null
  }
}

const workingWeek: Weekday[] = ['monday', 'tuesday', 'wednesday', 'thursday', 'friday']
const daysText = (days: Weekday[]) => daysOf(days, t, locale.value)
const roomText = (c: ConstantView | TeamConstantView) => roomOf(c, t, locale.value)

// What the manager sees, in the design's order: the name first only when that's the current choice.
const visibilities: ConstantVisibility[] = ['name', 'unnamed', 'busy']
const seesLabel = (v: ConstantVisibility, name: string) => (v === 'name' ? t('calendar.constant', { name }) : t(`constants.sees.${v}`))
async function setSees(c: ConstantView, managerSees: ConstantVisibility) {
  await save(c.id, { ...c, managerSees })
}

// ---- Add or edit ----
const editing = ref<string | null>(null)
const form = reactive<ConstantForm>({
  name: '', days: [...workingWeek], durationMinutes: 45, windowed: true, windowStart: '12:00', windowEnd: '14:00', managerSees: 'unnamed',
})
function startAdd() {
  Object.assign(form, { name: '', days: [...workingWeek], durationMinutes: 45, windowed: true, windowStart: '12:00', windowEnd: '14:00', managerSees: 'unnamed' })
  editing.value = 'new'
  error.value = null
}
function startEdit(c: ConstantView) {
  Object.assign(form, {
    name: c.name, days: [...c.days], durationMinutes: c.durationMinutes, windowed: !!c.windowStart,
    windowStart: c.windowStart ? hhmm(c.windowStart) : '12:00', windowEnd: c.windowEnd ? hhmm(c.windowEnd) : '14:00', managerSees: c.managerSees,
  })
  editing.value = c.id
  error.value = null
}
const fields = computed<ConstantFields>(() => ({
  name: form.name.trim(),
  days: weekdays.filter((d) => form.days.includes(d)),
  durationMinutes: Number(form.durationMinutes),
  windowStart: form.windowed ? `${form.windowStart}:00` : null,
  windowEnd: form.windowed ? `${form.windowEnd}:00` : null,
  managerSees: form.managerSees,
}))
async function save(id: string | null, body: ConstantFields) {
  error.value = null
  try {
    if (id) await memberApi.updateConstant(id, body)
    else await memberApi.addConstant(body)
    editing.value = null
    await load()
  } catch (e) {
    error.value = e instanceof ApiError && e.status === 400 ? Object.values(e.fieldErrors)[0]?.[0] ?? t('constants.failed') : t('constants.failed')
  }
}
const skippedDay = (date: string) => new Intl.DateTimeFormat(locale.value, { weekday: 'long', day: 'numeric', month: 'short', timeZone: 'UTC' }).format(new Date(`${date}T00:00:00Z`))
async function unskip(c: ConstantView) {
  error.value = null
  try {
    await memberApi.unskipConstant(c.id)
    await load()
  } catch {
    error.value = t('constants.failed')
  }
}
// ---- What each one is for: notes and links, and your recurring work ----
async function saveNotes(c: ConstantView, body: ItemDetails) {
  const saved = await memberApi.setConstantDetails(c.id, body)
  mine.value = mine.value.map((x) => (x.id === c.id ? saved : x))
}
const recurring = ref<RecurringView[]>([])
onMounted(async () => {
  recurring.value = await memberApi.recurring().catch(() => [])
})
const budget = (r: RecurringView) => t('itemNotes.budget', { min: formatMinutes(r.minMinutes, locale.value), max: formatMinutes(r.maxMinutes, locale.value) })
async function saveRecurring(r: RecurringView, body: ItemDetails) {
  const saved = await memberApi.setRecurringDetails(r.id, body)
  recurring.value = recurring.value.map((x) => (x.id === r.id ? saved : x))
}
async function removeRecurring(r: RecurringView) {
  if (typeof window !== 'undefined' && !window.confirm(t('itemNotes.removeConfirm', { title: r.title }))) return
  try {
    await memberApi.removeRecurring(r.id)
    recurring.value = recurring.value.filter((x) => x.id !== r.id)
  } catch {
    error.value = t('itemNotes.failed')
  }
}

async function remove(c: ConstantView) {
  await memberApi.removeConstant(c.id).catch(() => (error.value = t('constants.failed')))
  editing.value = null
  await load()
}
</script>

<template>
  <div class="wrap">
    <div class="priv" role="note">
      <div>
        <b>{{ t('constants.privTitle') }}</b> {{ t('constants.privLead') }}
        <ul>
          <li>{{ t('constants.privNever') }}</li>
          <li>{{ t('constants.privNoRecord') }}</li>
          <li>{{ t('constants.privManager') }}</li>
        </ul>
      </div>
    </div>

    <p v-if="failed" class="card error" role="alert">{{ t('constants.loadFailed') }} <button class="link" type="button" @click="load">{{ t('common.retry') }}</button></p>
    <p v-else-if="!loaded" class="muted">{{ t('common.loading') }}</p>
    <template v-else>
      <p class="sec">{{ t('constants.yours') }}</p>
      <div class="card list">
        <p v-if="!mine.length && editing !== 'new'" class="cr empty">{{ t('templates.constants.empty') }}</p>
        <template v-for="c in mine" :key="c.id">
          <div v-if="editing !== c.id" class="cr">
            <span class="dot" aria-hidden="true"></span>
            <div class="nm">
              <span class="t">{{ c.name }}</span><span class="s">{{ daysText(c.days) }} · {{ roomText(c) }}</span>
              <span v-if="c.skippedOn" class="s skipped">{{ t('constants.skippedOn', { day: skippedDay(c.skippedOn) }) }} · <button class="link" type="button" @click="unskip(c)">{{ t('constants.unskip') }}</button></span>
            </div>
            <label class="fld">
              {{ t('constants.managerSees') }}
              <select :value="c.managerSees" @change="setSees(c, ($event.target as HTMLSelectElement).value as ConstantVisibility)">
                <option v-for="v in visibilities" :key="v" :value="v">{{ seesLabel(v, c.name) }}</option>
              </select>
            </label>
            <button class="btn sm" type="button" @click="startEdit(c)">{{ t('constants.edit') }}</button>
            <ItemNotes class="row-notes" kind="constant" :note="c.note" :link="c.link" :save="(body: ItemDetails) => saveNotes(c, body)" />
          </div>
          <ConstantEditor v-else id="constant-edit" :form="form" :error="error" removable @save="save(c.id, fields)" @cancel="editing = null" @remove="remove(c)" />
        </template>
        <ConstantEditor v-if="editing === 'new'" :form="form" :error="error" @save="save(null, fields)" @cancel="editing = null" />
        <div v-else class="cr">
          <button class="btn" type="button" @click="startAdd">{{ t('constants.add') }}</button>
          <span class="s">{{ t('constants.chatbotHint') }}</span>
        </div>
      </div>

      <section v-if="suggestions.length || teamSuggestions.length" class="card suggest" :aria-label="t('templates.constants.title')">
        <p class="ch">{{ t('templates.constants.title') }}</p>
        <p class="s intro">{{ t('templates.constants.intro') }}</p>
        <p v-if="error && !editing" class="error" role="alert">{{ error }}</p>
        <ConstantSuggestions :suggestions="suggestions" :added="mineNames" :busy-key="suggesting" @add="addSuggestion" />
        <ConstantSuggestions v-for="g in teamSuggestions" :key="g.team" :title="t('templates.constants.team', { team: g.team })" :suggestions="g.suggestions"
          :added="mineNames" :busy-key="suggesting" @add="addSuggestion" />
      </section>

      <template v-if="team.length">
        <p class="sec">{{ t('constants.setByManager') }}</p>
        <div class="card list">
          <div v-for="c in team" :key="c.id" class="cr">
            <span class="dot" aria-hidden="true"></span>
            <div class="nm">
              <span class="t">{{ c.name }}</span>
              <span class="s">{{ daysText(c.days) }} · {{ roomText(c) }} · {{ c.setBy ? t('constants.setBy', { name: c.setBy, team: c.team }) : t('constants.forTeam', { team: c.team }) }}</span>
            </div>
            <span class="chip">{{ t('calendar.constantTeam') }}</span>
            <ItemNotes v-if="c.note || c.link" class="row-notes" kind="constant" :note="c.note" :link="c.link" :can-edit="false" />
          </div>
        </div>
      </template>

      <template v-if="recurring.length">
        <p class="sec">{{ t('itemNotes.recurringTitle') }}</p>
        <p class="s">{{ t('itemNotes.recurringHint') }}</p>
        <div class="card list" data-recurring-list>
          <div v-for="r in recurring" :key="r.id" class="cr">
            <span class="dot rec" aria-hidden="true"></span>
            <div class="nm"><span class="t" dir="auto">{{ r.title }}</span><span class="s">{{ budget(r) }}</span></div>
            <ItemNotes class="row-notes" kind="recurring" :note="r.note" :link="r.link" :save="(body: ItemDetails) => saveRecurring(r, body)" :remove="() => removeRecurring(r)" />
          </div>
        </div>
      </template>
    </template>
  </div>
</template>


<style scoped>
.wrap { max-inline-size: 900px; }
.priv { display: flex; gap: 12px; padding: 16px; border-radius: var(--radius); background: var(--constant-bg); border: 1px solid #a7f3d0; color: #064e3b; font-size: 13px; }
.priv ul { margin: 6px 0 0; padding-inline-start: 18px; display: flex; flex-direction: column; gap: 4px; }
.sec { font-size: 13px; font-weight: 600; color: var(--accent-ink); margin: 24px 0 10px; text-transform: uppercase; letter-spacing: 0.04em; }
.list { padding: 0; }
.empty { margin: 0; color: var(--muted); font-size: 13px; }
.suggest { margin-block-start: 16px; display: flex; flex-direction: column; gap: 12px; }
.suggest .ch, .suggest .intro, .suggest .error { margin: 0; }
.cr { display: flex; flex-wrap: wrap; align-items: center; gap: 16px; padding: 16px 20px; border-block-start: 1px solid var(--line-soft); }
.cr:first-child { border-block-start: 0; }
.dot { inline-size: 10px; block-size: 10px; border-radius: 3px; background: var(--constant-bg); border: 1px dashed var(--constant-line); flex: none; }
.row-notes { flex: 1 1 100%; }
.dot.rec { background: #ecfdf5; border: 1px solid #047857; }
.nm { flex: 1 1 260px; display: flex; flex-direction: column; gap: 2px; }
.nm .s { font-size: 12.5px; }
.fld { display: flex; flex-direction: column; gap: 4px; font-size: 12px; font-weight: 500; color: var(--ink-2); }
.fld select { block-size: 34px; border: 1px solid var(--line-2); border-radius: var(--radius-sm); padding-inline: 10px; font: inherit; font-size: 13px; color: var(--ink); background: var(--surface); min-inline-size: 220px; }
</style>
