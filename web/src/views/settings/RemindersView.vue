<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiError } from '../../api/http'
import { maxIntervalMinutes, minIntervalMinutes, remindersApi, type ReminderLevel, type ReminderLevelInput } from '../../api/reminders'
import { levelName, levelSummary, splitInterval, toMinutes, type IntervalUnit } from '../../lib/reminders'

/**
 * Reminders (Admin): how persistently Kept reminds people about tasks someone gave them until they reply. Kept ships
 * Gentle, Firm and Relentless; an admin edits them, adds their own, deletes any but the default and picks the default.
 * Per level: how often the bundled reminder repeats, whether it also comes when a block ends, and whether it also goes
 * by Slack DM. Managers set each person's level on their page; the person sees it, read-only, in My settings → Notifications.
 */
const { t, locale } = useI18n()
const levels = ref<ReminderLevel[] | null>(null)
const error = ref('')

async function load() {
  error.value = ''
  try {
    levels.value = await remindersApi.levels()
  } catch {
    error.value = t('reminders.loadFailed')
  }
}
onMounted(load)

interface Form {
  name: string
  value: number
  unit: IntervalUnit
  atBlockEnd: boolean
  bySlack: boolean
  isDefault: boolean
}
const blank = (): Form => ({ name: '', value: 1, unit: 'hours', atBlockEnd: true, bySlack: false, isDefault: false })
const editing = ref<string | null>(null)
const form = reactive<Form>(blank())
const formError = ref('')
const adding = reactive<Form>(blank())
const addError = ref('')
const busy = ref(false)

function edit(level: ReminderLevel) {
  editing.value = level.id
  formError.value = ''
  Object.assign(form, { name: level.name ?? '', ...splitInterval(level.intervalMinutes), atBlockEnd: level.atBlockEnd, bySlack: level.bySlack, isDefault: level.isDefault })
}

function input(f: Form): ReminderLevelInput | null {
  const minutes = toMinutes(f.value, f.unit)
  if (!Number.isFinite(minutes) || minutes < minIntervalMinutes || minutes > maxIntervalMinutes) return null
  return { name: f.name.trim() || null, intervalMinutes: minutes, atBlockEnd: f.atBlockEnd, bySlack: f.bySlack, isDefault: f.isDefault }
}

function problem(e: unknown) {
  if (e instanceof ApiError && e.status === 400) return Object.values(e.fieldErrors)[0]?.[0] ?? t('reminders.invalid')
  if (e instanceof ApiError && e.status === 409) return t('reminders.cantDeleteDefault')
  return t('reminders.failed')
}

async function save(level: ReminderLevel) {
  const body = input(form)
  if (!body) {
    formError.value = t('reminders.intervalRange')
    return
  }
  busy.value = true
  try {
    await remindersApi.update(level.id, body)
    editing.value = null
    await load()
  } catch (e) {
    formError.value = problem(e)
  } finally {
    busy.value = false
  }
}

async function makeDefault(level: ReminderLevel) {
  busy.value = true
  error.value = ''
  try {
    await remindersApi.update(level.id, { name: level.name, intervalMinutes: level.intervalMinutes, atBlockEnd: level.atBlockEnd, bySlack: level.bySlack, isDefault: true })
    await load()
  } catch (e) {
    error.value = problem(e)
  } finally {
    busy.value = false
  }
}

async function remove(level: ReminderLevel) {
  busy.value = true
  try {
    await remindersApi.remove(level.id)
    editing.value = null
    await load()
  } catch (e) {
    formError.value = problem(e)
  } finally {
    busy.value = false
  }
}

async function add() {
  addError.value = ''
  const body = input(adding)
  if (!body) {
    addError.value = t('reminders.intervalRange')
    return
  }
  if (!body.name) {
    addError.value = t('reminders.nameNeeded')
    return
  }
  busy.value = true
  try {
    await remindersApi.create(body)
    Object.assign(adding, blank())
    await load()
  } catch (e) {
    addError.value = problem(e)
  } finally {
    busy.value = false
  }
}

const defaultName = computed(() => {
  const d = levels.value?.find((l) => l.isDefault)
  return d ? levelName(d, t) : ''
})
</script>

<template>
  <div class="page-reminders">
    <div class="card explain">
      <h2>{{ t('reminders.title') }}</h2>
      <p class="s">{{ t('reminders.lead') }}</p>
      <p class="s">{{ t('reminders.howItWorks') }}</p>
    </div>

    <p v-if="error" class="error" role="alert">{{ error }} <button class="link" type="button" @click="load">{{ t('common.retry') }}</button></p>
    <p v-else-if="!levels" class="muted">{{ t('common.loading') }}</p>

    <section v-if="levels" class="card tablecard" :aria-label="t('reminders.tableLabel')">
      <table class="tbl">
        <thead>
          <tr><th>{{ t('reminders.level') }}</th><th>{{ t('reminders.how') }}</th><th class="num">{{ t('reminders.people') }}</th><th>{{ t('reminders.default') }}</th><th></th></tr>
        </thead>
        <tbody>
          <template v-for="level in levels" :key="level.id">
            <tr>
              <td><b>{{ levelName(level, t) }}</b></td>
              <td class="s">{{ levelSummary(level, t, locale) }}</td>
              <td class="num">{{ level.people }}</td>
              <td>
                <span v-if="level.isDefault" class="chip ok">{{ t('reminders.isDefault') }}</span>
                <button v-else class="btn sm" type="button" :disabled="busy" @click="makeDefault(level)">{{ t('reminders.makeDefault') }}</button>
              </td>
              <td><button v-if="editing !== level.id" class="btn sm" type="button" @click="edit(level)">{{ t('reminders.edit') }}</button></td>
            </tr>
            <tr v-if="editing === level.id" class="editrow">
              <td colspan="5">
                <form class="editform" @submit.prevent="save(level)">
                  <label class="field">
                    {{ t('reminders.name') }}
                    <input v-model="form.name" maxlength="60" :required="!level.key" :placeholder="level.key ? t(`reminders.shipped.${level.key}`) : ''" />
                  </label>
                  <fieldset class="field every">
                    <legend>{{ t('reminders.interval') }}</legend>
                    <input v-model.number="form.value" type="number" min="1" step="any" required :aria-label="t('reminders.intervalValue')" />
                    <select v-model="form.unit" :aria-label="t('reminders.intervalUnit')">
                      <option value="minutes">{{ t('reminders.unit.minutes') }}</option>
                      <option value="hours">{{ t('reminders.unit.hours') }}</option>
                      <option value="days">{{ t('reminders.unit.days') }}</option>
                    </select>
                  </fieldset>
                  <label class="check"><input v-model="form.atBlockEnd" type="checkbox" />{{ t('reminders.atBlockEnd') }}</label>
                  <label class="check"><input v-model="form.bySlack" type="checkbox" />{{ t('reminders.bySlack') }}</label>
                  <div class="acts">
                    <button class="btn sm pri" type="submit" :disabled="busy">{{ t('reminders.save') }}</button>
                    <button class="btn sm" type="button" @click="editing = null">{{ t('reminders.cancel') }}</button>
                    <button v-if="!level.isDefault" class="btn sm" type="button" :disabled="busy" @click="remove(level)">{{ t('reminders.delete') }}</button>
                  </div>
                  <p v-if="level.isDefault" class="s note">{{ t('reminders.defaultNote') }}</p>
                  <p v-else-if="level.people > 0" class="s note">{{ t('reminders.deleteNote', { n: level.people, level: defaultName }, level.people) }}</p>
                  <p v-if="formError" class="error" role="alert">{{ formError }}</p>
                </form>
              </td>
            </tr>
          </template>
        </tbody>
      </table>
    </section>

    <section v-if="levels" class="card">
      <p class="ch">{{ t('reminders.add') }}</p>
      <form class="editform" @submit.prevent="add">
        <label class="field">{{ t('reminders.name') }}<input v-model="adding.name" maxlength="60" required /></label>
        <fieldset class="field every">
          <legend>{{ t('reminders.interval') }}</legend>
          <input v-model.number="adding.value" type="number" min="1" step="any" required :aria-label="t('reminders.intervalValue')" />
          <select v-model="adding.unit" :aria-label="t('reminders.intervalUnit')">
            <option value="minutes">{{ t('reminders.unit.minutes') }}</option>
            <option value="hours">{{ t('reminders.unit.hours') }}</option>
            <option value="days">{{ t('reminders.unit.days') }}</option>
          </select>
        </fieldset>
        <label class="check"><input v-model="adding.atBlockEnd" type="checkbox" />{{ t('reminders.atBlockEnd') }}</label>
        <label class="check"><input v-model="adding.bySlack" type="checkbox" />{{ t('reminders.bySlack') }}</label>
        <label class="check"><input v-model="adding.isDefault" type="checkbox" />{{ t('reminders.makeDefault') }}</label>
        <div class="acts"><button class="btn pri" type="submit" :disabled="busy">{{ t('reminders.add') }}</button></div>
        <p v-if="addError" class="error" role="alert">{{ addError }}</p>
      </form>
    </section>

    <div class="s">{{ t('reminders.footer') }}</div>
  </div>
</template>

<style scoped>
.page-reminders { display: flex; flex-direction: column; gap: 16px; max-inline-size: 1040px; }
.explain { display: flex; flex-direction: column; gap: 8px; padding: 20px; }
.explain h2 { margin: 0; font-size: 18px; }
.explain p { margin: 0; }
.s { font-size: 12.5px; }
.tablecard { padding: 8px 8px 4px; overflow-x: auto; }
.tbl { inline-size: 100%; border-collapse: collapse; min-inline-size: 640px; }
.tbl th { text-align: start; font-size: 12px; font-weight: 600; color: var(--muted); padding: 10px 12px; border-block-end: 1px solid var(--line); white-space: nowrap; }
.tbl td { padding: 14px 12px; border-block-end: 1px solid var(--line-soft); vertical-align: middle; }
.tbl .num { text-align: center; }
.editrow td { background: var(--hover); }
.editform { display: flex; flex-wrap: wrap; gap: 12px; align-items: flex-end; }
.editform .field { flex: 1 1 160px; }
.editform .field input, .editform .field select { block-size: 36px; }
.every { flex-direction: row; flex-wrap: wrap; gap: 8px; align-items: flex-end; }
.every legend { padding: 0; margin-block-end: 4px; }
.every input { inline-size: 80px; }
.check { display: inline-flex; align-items: center; gap: 8px; min-block-size: 36px; font-size: 13px; }
.acts { display: flex; flex-wrap: wrap; gap: 8px; }
.editform .error, .editform .note { flex-basis: 100%; margin: 0; font-size: 13px; }
</style>
