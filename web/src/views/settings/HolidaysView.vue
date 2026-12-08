<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { countryName, flag, holidaysApi, type Holiday, type HolidayCountry, type Holidays } from '../../api/holidays'
import { useLive } from '../../lib/live'

/**
 * Public holidays (Admin, issues #162 and #168). Opens on the next 60 days: one list by date across every country,
 * so a day shared by Malta and the Philippines shows once, with each country's tick and how many people are off.
 * By country: each country people work from, with its holidays for a year. Kept gives
 * everyone their country's ticked days as time off, so nobody adds them to their own calendar. Untick the days the
 * company works; add a day the list doesn't have (proclaimed at short notice, or regional). Someone's country comes
 * from their time zone until it is set in People and teams.
 */
const { t, locale } = useI18n()
const data = ref<Holidays | null>(null)
/** null: the next 60 days; a number: that year, by country. */
const year = ref<number | null>(null)
const failed = ref(false)
const notice = ref<{ text: string; bad?: boolean } | null>(null)

async function load() {
  failed.value = false
  try {
    data.value = await holidaysApi.get(year.value ?? undefined)
  } catch {
    failed.value = true
  }
}
onMounted(load)
useLive(['team'], load)

function go(step: number) {
  year.value = (year.value ?? new Date().getFullYear()) + step
  void load()
}
function show(next: 'ahead' | 'year') {
  if ((next === 'ahead') === (year.value === null)) return
  year.value = next === 'ahead' ? null : new Date().getFullYear()
  void load()
}

/** The days ahead by date: each date's holidays across countries, and how many people that leaves off. */
interface DateRow { date: string; entries: { country: HolidayCountry; holiday: Holiday }[]; off: number }
const total = computed(() => (data.value ? data.value.countries.reduce((n, c) => n + c.people.length, 0) + data.value.unplaced.length : 0))
const byDate = computed<DateRow[]>(() => {
  const rows = new Map<string, DateRow>()
  for (const c of data.value?.countries ?? []) {
    for (const h of c.holidays) {
      const row = rows.get(h.date) ?? { date: h.date, entries: [], off: 0 }
      row.entries.push({ country: c, holiday: h })
      if (h.off) row.off += c.people.length
      rows.set(h.date, row)
    }
  }
  return [...rows.values()].sort((a, b) => a.date.localeCompare(b.date))
})
/** Countries with nothing in the days ahead, named under the list so their absence isn't a surprise. */
const quiet = computed(() => (data.value?.countries ?? []).filter((c) => !c.holidays.length).map((c) => countryName(c.code, locale.value)).join(', '))
const inDays = (iso: string) => Math.round((Date.parse(`${iso}T00:00:00Z`) - Date.parse(`${today}T00:00:00Z`)) / 86_400_000)

const today = new Date().toISOString().slice(0, 10)
const longDay = (iso: string) =>
  new Date(`${iso}T12:00:00Z`).toLocaleDateString(locale.value, { weekday: 'long', day: 'numeric', month: 'long', timeZone: 'UTC' })
const day = (iso: string) =>
  new Date(`${iso}T12:00:00Z`).toLocaleDateString(locale.value, { weekday: 'short', day: 'numeric', month: 'short', timeZone: 'UTC' })
// Days already past fold away, so the year's remaining days come first.
const showPast = ref(new Set<string>())
const past = (c: HolidayCountry) => c.holidays.filter((h) => h.date < today)
const shown = (c: HolidayCountry) => (showPast.value.has(c.code) ? c.holidays : c.holidays.filter((h) => h.date >= today))
function revealPast(c: HolidayCountry) {
  showPast.value = new Set([...showPast.value, c.code])
}
const offCount = (c: HolidayCountry) => c.holidays.filter((h) => h.off).length
const names = (c: HolidayCountry) => c.people.map((p) => p.name).join(', ')

async function toggle(h: Holiday) {
  const off = !h.off
  // Through the reactive data, so the people-off count follows at once.
  h = data.value?.countries.flatMap((c) => c.holidays).find((x) => x.id === h.id) ?? h
  h.off = off
  try {
    await holidaysApi.setOff(h.id, off)
    notice.value = null
  } catch {
    h.off = !off
    notice.value = { text: t('holidays.failed'), bad: true }
  }
}

async function remove(h: Holiday) {
  try {
    await holidaysApi.remove(h.id)
    await load()
  } catch {
    notice.value = { text: t('holidays.failed'), bad: true }
  }
}

// One "add a day" form, open under one country at a time.
const adding = ref<string | null>(null)
const draft = reactive({ date: '', name: '' })
const addError = ref('')
function openAdd(c: HolidayCountry) {
  adding.value = adding.value === c.code ? null : c.code
  draft.date = ''
  draft.name = ''
  addError.value = ''
}
async function add(c: HolidayCountry) {
  addError.value = ''
  try {
    await holidaysApi.add({ country: c.code, date: draft.date, name: draft.name.trim() })
    adding.value = null
    await load()
  } catch {
    addError.value = t('holidays.add.failed')
  }
}

const unplacedNames = computed(() => data.value?.unplaced.map((p) => p.name).join(', ') ?? '')
</script>

<template>
  <div class="page-holidays">
    <p class="muted lead">{{ t('holidays.lead') }}</p>
    <p v-if="failed" class="card error" role="alert">{{ t('settings.loadFailed') }} <button class="link" type="button" @click="load">{{ t('common.retry') }}</button></p>
    <p v-else-if="!data" class="muted">{{ t('common.loading') }}</p>
    <template v-else>
      <p v-if="notice" class="banner" :class="{ bad: notice.bad }" role="status">{{ notice.text }}</p>
      <p v-if="data.fetchFailed" class="banner warn" role="status">{{ t('holidays.fetchFailed') }}</p>
      <p v-if="data.unplaced.length" class="banner warn" role="status">
        {{ t('holidays.unplaced', { names: unplacedNames }, data.unplaced.length) }}
        <RouterLink :to="{ name: 'settings-people' }">{{ t('holidays.setCountry') }}</RouterLink>
      </p>

      <div class="bar">
        <div class="seg" role="group" :aria-label="t('holidays.view')">
          <button type="button" :aria-pressed="data.year === null" @click="show('ahead')">{{ t('holidays.ahead') }}</button>
          <button type="button" :aria-pressed="data.year !== null" @click="show('year')">{{ t('holidays.byCountry') }}</button>
        </div>
        <div v-if="data.year !== null" class="years" role="group" :aria-label="t('holidays.year')">
          <button class="btn sm" type="button" :aria-label="t('holidays.prevYear')" @click="go(-1)">‹</button>
          <b>{{ data.year }}</b>
          <button class="btn sm" type="button" :aria-label="t('holidays.nextYear')" @click="go(1)">›</button>
        </div>
        <span v-else class="s">{{ t('holidays.range', { from: day(data.from), to: day(data.to) }) }}</span>
      </div>

      <p v-if="!data.countries.length" class="card empty">{{ t('holidays.none') }}</p>

      <!-- The next 60 days: one list by date across countries. -->
      <template v-else-if="data.year === null">
        <p v-if="!byDate.length" class="card empty">{{ t('holidays.noneAhead') }}</p>
        <section v-else class="card ahead" :aria-label="t('holidays.ahead')">
          <article v-for="r in byDate" :key="r.date" class="when" :class="{ all: r.off === total, none: r.off === 0 }">
            <header class="whenhead">
              <h3>{{ longDay(r.date) }}</h3>
              <span class="s">{{ r.date === today ? t('holidays.today') : t('holidays.inDays', { n: inDays(r.date) }, inDays(r.date)) }}</span>
              <span class="chip" :class="r.off === total ? 'warn' : r.off ? 'accent' : ''">
                {{ r.off === total ? t('holidays.everyoneOff') : t('holidays.peopleOff', { off: r.off, n: total }) }}
              </span>
            </header>
            <ul class="days">
              <li v-for="e in r.entries" :key="e.holiday.id" :class="{ working: !e.holiday.off }">
                <label class="check">
                  <input type="checkbox" :checked="e.holiday.off" @change="toggle(e.holiday)" />
                  <span class="flag" aria-hidden="true">{{ flag(e.country.code) }}</span>
                  <span class="cname">{{ countryName(e.country.code, locale) }}</span>
                  <span class="name">{{ e.holiday.name }}<span v-if="e.holiday.localName" class="s local"> · {{ e.holiday.localName }}</span></span>
                </label>
                <span class="s count">{{ e.holiday.off ? t('holidays.countOff', e.country.people.length) : t('holidays.working') }}</span>
              </li>
            </ul>
          </article>
        </section>
        <p v-if="quiet" class="s">{{ t('holidays.quiet', { countries: quiet }) }}</p>
      </template>

      <section v-for="c in data.year === null ? [] : data.countries" :key="c.code" class="card country" :aria-labelledby="`h-${c.code}`">
        <div class="head">
          <h2 :id="`h-${c.code}`"><span class="flag" aria-hidden="true">{{ flag(c.code) }}</span> {{ countryName(c.code, locale) }}</h2>
          <span class="s">{{ t('holidays.offCount', { off: offCount(c), n: c.holidays.length }) }}</span>
        </div>
        <p class="s who">{{ t('holidays.people', { names: names(c) }, c.people.length) }}</p>
        <p v-if="c.code === 'UA'" class="banner note">{{ t('holidays.ukraine') }}</p>
        <p v-if="!c.covered" class="banner note">{{ t('holidays.notCovered') }}</p>
        <p v-else class="s src">{{ t('holidays.source', { source: c.source }) }}</p>

        <button v-if="past(c).length && !showPast.has(c.code)" class="link more" type="button" @click="revealPast(c)">{{ t('holidays.showPast', past(c).length) }}</button>
        <ul v-if="shown(c).length" class="days">
          <li v-for="h in shown(c)" :key="h.id" :class="{ past: h.date < today, working: !h.off }">
            <label class="check">
              <input type="checkbox" :checked="h.off" @change="toggle(h)" />
              <span class="date">{{ day(h.date) }}</span>
              <span class="name">{{ h.name }}<span v-if="h.localName" class="s local"> · {{ h.localName }}</span></span>
            </label>
            <span v-if="h.manual" class="chip">{{ t('holidays.manual') }}</span>
            <button v-if="h.manual" class="btn sm soft" type="button" @click="remove(h)">{{ t('holidays.remove') }}</button>
            <span v-else-if="!h.off" class="s">{{ t('holidays.working') }}</span>
          </li>
        </ul>

        <div>
          <button class="btn sm" type="button" :aria-expanded="adding === c.code" @click="openAdd(c)">{{ t('holidays.add.open') }}</button>
        </div>
        <form v-if="adding === c.code" class="add" @submit.prevent="add(c)">
          <label class="field">{{ t('holidays.add.date') }}<input v-model="draft.date" type="date" required :min="data.from" :max="data.to" /></label>
          <label class="field wide">{{ t('holidays.add.name') }}<input v-model="draft.name" maxlength="200" required :placeholder="t('holidays.add.placeholder')" /></label>
          <button class="btn pri" type="submit">{{ t('holidays.add.save') }}</button>
          <p v-if="addError" class="error" role="alert">{{ addError }}</p>
        </form>
      </section>
    </template>
  </div>
</template>

<style scoped>
.page-holidays { display: flex; flex-direction: column; gap: 16px; max-inline-size: 820px; }
.lead, .page-holidays > .banner { margin: 0; }
.bar { display: flex; flex-wrap: wrap; align-items: center; gap: 10px 16px; }
.years { display: flex; align-items: center; gap: 10px; }
.ahead { padding: 8px 20px; }
.when { padding-block: 14px; border-block-end: 1px solid var(--line); }
.when:last-child { border-block-end: 0; }
.whenhead { display: flex; flex-wrap: wrap; align-items: baseline; gap: 4px 10px; margin-block-end: 4px; }
.whenhead h3 { margin: 0; font-size: 15px; }
.whenhead .chip { margin-inline-start: auto; }
.cname { flex: none; inline-size: 7.5em; color: var(--muted); font-size: 13px; }
.count { white-space: nowrap; }
.src { margin: -6px 0 0; }
.years b { font-size: 16px; min-inline-size: 3em; text-align: center; }
.empty { padding: 20px; margin: 0; }
.country { display: flex; flex-direction: column; gap: 12px; padding: 20px; }
.head { display: flex; flex-wrap: wrap; gap: 4px 12px; align-items: baseline; justify-content: space-between; }
.head h2 { margin: 0; font-size: 18px; }
.flag { font-size: 18px; }
.who { margin: -6px 0 0; }
.note { margin: 0; }
.more { align-self: flex-start; font-size: 13px; }
.days { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; }
.days li { display: flex; align-items: center; gap: 10px; padding-block: 8px; border-block-end: 1px solid var(--line-soft); min-block-size: 36px; }
.days li:last-child { border-block-end: 0; }
.days li.past { opacity: 0.55; }
.days li.working .name { color: var(--muted); }
.check { display: flex; align-items: center; gap: 10px; flex: 1; min-inline-size: 0; cursor: pointer; font-weight: 400; }
.check input { inline-size: 18px; block-size: 18px; flex: none; }
.date { flex: none; inline-size: 7.5em; font-variant-numeric: tabular-nums; color: var(--muted); font-size: 13px; }
.name { min-inline-size: 0; }
.local { white-space: nowrap; }
.add { display: flex; flex-wrap: wrap; gap: 12px; align-items: flex-end; padding: 12px; border-radius: var(--radius-sm); background: var(--bg); }
.add .field { flex: 0 1 170px; }
.add .field.wide { flex: 1 1 220px; }
.add input { inline-size: 100%; }
.add .error { flex-basis: 100%; margin: 0; }
@media (max-width: 720px) {
  .days li { flex-wrap: wrap; }
  .check { flex-wrap: wrap; row-gap: 2px; }
  .date, .cname { inline-size: auto; }
  .name { flex-basis: calc(100% - 28px); margin-inline-start: 28px; }
  .local { white-space: normal; }
}
</style>
