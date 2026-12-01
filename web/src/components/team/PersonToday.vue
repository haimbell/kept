<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { teamApi, type PersonApp, type PersonToday } from '../../api/team'
import { loc } from '../../api/sources'
import type { IconName } from '../Icon.vue'
import ProviderIcon from '../sources/ProviderIcon.vue'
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

/**
 * Setup is what matters here only until it's done: an app to connect, a sync failing or waiting, a sign-in to redo, or
 * never having used Kept. Then the card steps aside for one line, "Last active: today 09:48 · 2 apps syncing".
 */
const sources = computed(() => today.value?.apps.filter((a) => a.kind === 'source' && !a.sample) ?? [])
const unfinished = computed(() => !!today.value && (!today.value.lastActiveAt || !sources.value.length || sources.value.some((a) => a.health !== 'ok')))
const doneLine = computed(() => [
  today.value?.lastActiveAt ? t('personToday.lastActive', { when: seen(today.value.lastActiveAt) }) : '',
  t('personToday.appsSyncing', { n: sources.value.length }, sources.value.length),
].filter(Boolean).join(' · '))
</script>

<template>
  <span v-if="today && !unfinished" class="s pt-done" role="status">{{ doneLine }}</span>
  <p v-else-if="error && !today" class="s error pt-done" role="alert">{{ t('personToday.error') }} <button class="link" type="button" @click="load">{{ t('common.retry') }}</button></p>
  <section v-else-if="today" class="card pt" :aria-label="t('personToday.label', { name: personName })">
    <div class="pt-top">
      <p class="ch">{{ t('personToday.title') }}</p>
      <span v-if="today" class="pt-active" role="status">
        {{ today.lastActiveAt ? t('personToday.lastActive', { when: seen(today.lastActiveAt) }) : t('personToday.neverActive') }}
      </span>
    </div>
    <p class="s pt-lead">{{ t('personToday.lead', { name: personName }) }}</p>
    <template v-if="today">
      <p v-if="!today.apps.length" class="s">{{ t('personToday.noApps', { name: personName }) }}</p>
      <ul v-else class="pt-list">
        <li v-for="(a, i) in today.apps" :key="i">
          <ProviderIcon :provider="a.kind === 'source' ? a.provider : null" :icon="a.icon as IconName" size="sm" />
          <span class="pt-what">
            <span class="pt-name">{{ loc(a.name, locale) }}<span v-if="a.sample" class="chip pt-sample">{{ t('personToday.sample') }}</span><span v-if="a.health" class="chip" :class="health[a.health]">{{ t(`personToday.health.${a.health}`) }}</span></span>
            <span class="s">{{ t('personToday.connectedSince', { date: since(a.connectedAt) }) }} · {{ lastLine(a) }}</span>
          </span>
        </li>
      </ul>
      <p class="s pt-hint">{{ t('personToday.hint') }}</p>
    </template>
  </section>
</template>

<style scoped>
.pt { flex-basis: 100%; margin-block-start: 4px; border-color: #fed7aa; background: #fffbf5; }
.pt-done { color: var(--muted); }
.pt-lead { margin: 0 0 8px; }
.pt-top { display: flex; flex-wrap: wrap; align-items: baseline; justify-content: space-between; gap: 4px 16px; margin-block-end: 8px; }
.pt-top .ch { margin: 0; }
.pt-active { font-size: 13px; color: var(--ink-2, var(--ink)); }
.pt-list { list-style: none; margin: 0; padding: 0; display: flex; flex-wrap: wrap; gap: 8px 24px; }
.pt-list li { display: flex; align-items: center; gap: 10px; flex: 0 1 320px; min-inline-size: 0; }
.pt-what { flex: 1 1 auto; min-inline-size: 0; display: flex; flex-direction: column; gap: 2px; }
.pt-name { font-size: 13px; font-weight: 600; display: inline-flex; align-items: center; gap: 6px; }
.pt-sample { block-size: 18px; font-size: 11px; }
.pt-hint { margin: 8px 0 0; color: var(--faint); }
</style>
