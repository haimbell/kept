<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { teamApi, type PersonApp, type PersonToday } from '../../api/team'
import { loc } from '../../api/sources'
import type { IconName } from '../Icon.vue'
import DayCalendar from '../DayCalendar.vue'
import ProviderIcon from '../sources/ProviderIcon.vue'
import type { CalendarItem } from '../../lib/planCalendar'
import { calendarItems, groupLabel, managerEntries, titleLines, type ManagerEntry } from '../../lib/managerCalendar'
import { addDays, formatTime, todayIn } from '../../lib/time'

/**
 * An admin's look at someone today, on the Person screen: their day on the same calendar as the week (tasks by name,
 * meetings and private work busy), every app they connected with how it is syncing, and when they were last active.
 * Only whether and when: never the account, the error or anything Kept read. Times are in their time zone.
 */
const props = defineProps<{ userId: string; personName: string }>()
const { t, locale } = useI18n()

const today = ref<PersonToday | null>(null)
const error = ref(false)
async function load() {
  error.value = false
  try {
    today.value = await teamApi.today(props.userId)
  } catch {
    today.value = null
    error.value = true
  }
}
watch(() => props.userId, load, { immediate: true })

const zone = computed(() => today.value?.timeZone ?? 'UTC')

/** "today 10:42", "yesterday 18:05" or "28 Nov 10:42", in their time zone. */
function seen(iso: string): string {
  const time = formatTime(iso, zone.value, locale.value)
  const day = todayIn(zone.value, new Date(iso))
  const now = todayIn(zone.value)
  if (day === now) return t('personToday.todayAt', { time })
  if (day === addDays(now, -1)) return t('personToday.yesterdayAt', { time })
  const date = new Intl.DateTimeFormat(locale.value, { day: 'numeric', month: 'short', timeZone: zone.value }).format(new Date(iso))
  return t('personToday.dateAt', { date, time })
}
const since = (iso: string) => new Intl.DateTimeFormat(locale.value, { day: 'numeric', month: 'short', year: 'numeric', timeZone: zone.value }).format(new Date(iso))

const health: Record<NonNullable<PersonApp['health']>, string> = { ok: 'ok', waiting: 'waiting', failing: 'err', reconnect: 'warn' }
function lastLine(a: PersonApp): string {
  if (a.kind === 'chatbot') return a.lastSyncAt ? t('personToday.lastUsed', { when: seen(a.lastSyncAt) }) : t('personToday.notUsed')
  return a.lastSyncAt ? t('personToday.lastSync', { when: seen(a.lastSyncAt) }) : t('personToday.neverSynced')
}

// Short tasks back to back are one "N tasks" block, as on the week (lib/managerCalendar).
const entries = computed(() => (today.value ? managerEntries(today.value.day) : new Map<string, ManagerEntry>()))
const items = computed<CalendarItem[]>(() => calendarItems(entries.value))
const label = (key: string) => {
  const e = entries.value.get(key)
  const i = e?.item
  if (e?.group) return groupLabel(e.group, (n) => t('person.group.count', { n }, n))
  return i?.kind === 'task' ? (i.title ?? '') : i?.kind === 'busy' ? t('person.week.busy') : i?.kind === 'off' ? t('person.week.off') : ''
}
</script>

<template>
  <section class="card pt" :aria-label="t('personToday.label', { name: personName })">
    <div class="pt-top">
      <p class="ch">{{ t('personToday.title') }}</p>
      <span v-if="today" class="pt-active" role="status">
        {{ today.lastActiveAt ? t('personToday.lastActive', { when: seen(today.lastActiveAt) }) : t('personToday.neverActive') }}
      </span>
    </div>
    <p v-if="error" class="error" role="alert">{{ t('personToday.error') }} <button class="link" type="button" @click="load">{{ t('common.retry') }}</button></p>
    <p v-else-if="!today" class="muted">{{ t('common.loading') }}</p>

    <div v-else class="pt-cols">
      <div class="pt-day">
        <DayCalendar :day-start="today.day.dayStart" :time-zone="zone" :items="items" :hour-height="40" :working-hours="today.day.workingHours" :legend="false" :label="t('personToday.title')">
          <template #block="{ item, height }"><span class="t pt-clamp" :title="label(item.key)" :style="{ '-webkit-line-clamp': titleLines(height) }">{{ label(item.key) }}</span></template>
        </DayCalendar>
      </div>

      <div class="pt-apps">
        <p class="s pt-sub">{{ t('personToday.apps') }}</p>
        <p v-if="!today.apps.length" class="s">{{ t('personToday.noApps', { name: personName }) }}</p>
        <ul v-else class="pt-list">
          <li v-for="(a, i) in today.apps" :key="i">
            <ProviderIcon :provider="a.kind === 'source' ? a.provider : null" :icon="a.icon as IconName" size="sm" />
            <span class="pt-what">
              <span class="pt-name">{{ loc(a.name, locale) }}<span v-if="a.sample" class="chip pt-sample">{{ t('personToday.sample') }}</span></span>
              <span class="s">{{ t('personToday.connectedSince', { date: since(a.connectedAt) }) }} · {{ lastLine(a) }}</span>
            </span>
            <span v-if="a.health" class="chip" :class="health[a.health]">{{ t(`personToday.health.${a.health}`) }}</span>
          </li>
        </ul>
        <p class="s pt-hint">{{ t('personToday.hint') }}</p>
      </div>
    </div>
  </section>
</template>

<style scoped>
.pt { margin-block-end: 16px; }
.pt-top { display: flex; flex-wrap: wrap; align-items: baseline; justify-content: space-between; gap: 4px 16px; margin-block-end: 8px; }
.pt-top .ch { margin: 0; }
.pt-active { font-size: 13px; color: var(--ink-2, var(--ink)); }
.pt-cols { display: flex; flex-wrap: wrap; gap: 16px; align-items: flex-start; }
.pt-day { flex: 1 1 240px; min-inline-size: 0; max-inline-size: 420px; }
.pt-apps { flex: 2 1 280px; min-inline-size: 0; }
.pt-sub { margin: 0 0 4px; font-weight: 600; }
.pt-list { list-style: none; margin: 0; padding: 0; }
.pt-list li { display: flex; align-items: center; gap: 10px; padding: 8px 0; border-block-start: 1px solid var(--grid); }
.pt-list li:first-child { border-block-start: 0; }
.pt-what { flex: 1 1 auto; min-inline-size: 0; display: flex; flex-direction: column; gap: 2px; }
.pt-name { font-size: 13px; font-weight: 600; display: inline-flex; align-items: center; gap: 6px; }
.pt-sample { block-size: 18px; font-size: 11px; }
.pt-hint { margin: 8px 0 0; color: var(--faint); }
.pt-clamp { display: -webkit-box; -webkit-box-orient: vertical; overflow: hidden; overflow-wrap: anywhere; }
</style>
