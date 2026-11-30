<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { remindersApi, type TeamWaiting } from '../../api/reminders'
import { shownTitle } from '../../lib/privateTitle'
import { levelName, waitedFor } from '../../lib/reminders'
import { formatTime } from '../../lib/time'
import { currentUser } from '../../session'

/**
 * Team: what is waiting for each member's reply (tasks someone gave them that they haven't accepted, given a time for,
 * or said they can't do by then): for how long, how many reminders went out, whether they have seen it, and their
 * reminder level, which the manager can change here. Below, the last week's "can't by then" replies with their reasons.
 * The members never see this about themselves.
 */
const props = defineProps<{ teamId: string; refresh?: number }>()
const { t, locale } = useI18n()
const data = ref<TeamWaiting | null>(null)
const failed = ref(false)
const saving = ref<string | null>(null)
const now = ref(new Date())

async function load() {
  try {
    data.value = await remindersApi.teamWaiting(props.teamId)
    now.value = new Date()
    failed.value = false
  } catch {
    failed.value = true
  }
}
watch(() => [props.teamId, props.refresh], load, { immediate: true })

const zone = computed(() => currentUser.value?.timeZone ?? 'UTC')
const when = (iso: string) =>
  `${new Intl.DateTimeFormat(locale.value, { weekday: 'short', timeZone: zone.value }).format(new Date(iso))} ${formatTime(iso, zone.value, locale.value)}`
const waiting = computed(() => data.value?.people.filter((p) => p.waiting.length > 0) ?? [])
const total = computed(() => waiting.value.reduce((n, p) => n + p.waiting.length, 0))
const defaultLevel = computed(() => data.value?.levels.find((l) => l.isDefault))

async function setLevel(userId: string, value: string) {
  saving.value = userId
  try {
    await remindersApi.setPerson(userId, value === 'default' ? null : value)
    await load()
  } catch {
    failed.value = true
  } finally {
    saving.value = null
  }
}
</script>

<template>
  <section v-if="data && (total > 0 || data.cantByThen.length > 0)" class="card waiting" :aria-label="t('team.waiting.title')">
    <div class="head">
      <p class="ch">{{ t('team.waiting.title') }}</p>
      <span class="s">{{ t('team.waiting.lead', { n: total }, total) }}</span>
    </div>

    <div v-for="p in waiting" :key="p.userId" class="person">
      <div class="prow">
        <RouterLink class="pn" :to="{ name: 'person', params: { userId: p.userId } }">{{ p.name }}</RouterLink>
        <label class="lvl">
          <span class="s">{{ t('team.waiting.level') }}</span>
          <select :value="p.levelIsDefault ? 'default' : p.levelId" :disabled="saving === p.userId" @change="setLevel(p.userId, ($event.target as HTMLSelectElement).value)">
            <option value="default">{{ t('team.waiting.orgDefault', { level: defaultLevel ? levelName(defaultLevel, t) : '' }) }}</option>
            <option v-for="l in data.levels" :key="l.id" :value="l.id">{{ levelName(l, t) }}</option>
          </select>
        </label>
      </div>
      <ul class="tasks">
        <li v-for="w in p.waiting" :key="w.taskId" class="task">
          <span class="t">{{ shownTitle(w.title, t) }}</span>
          <span class="chips">
            <span v-if="w.from" class="chip">{{ t('calendar.source.person', { name: w.from }) }}</span>
            <span class="chip" :class="{ warn: now.getTime() - Date.parse(w.waitingSince) > 24 * 3600_000 }">{{ t('team.waiting.for', { time: waitedFor(w.waitingSince, now, locale) }) }}</span>
            <span class="chip">{{ t('team.waiting.reminders', { n: w.reminders }, w.reminders) }}</span>
            <span v-if="w.seenAt" class="chip ok">{{ t('team.waiting.seen', { when: when(w.seenAt) }) }}</span>
            <span v-else class="chip">{{ t('team.waiting.notSeen') }}</span>
            <span v-if="w.targetAt ?? w.deadlineAt" class="chip due">{{ t('team.waiting.due', { when: when((w.targetAt ?? w.deadlineAt)!) }) }}</span>
          </span>
        </li>
      </ul>
    </div>

    <template v-if="data.cantByThen.length">
      <p class="ch sub">{{ t('team.waiting.cantTitle') }}</p>
      <table class="tbl narrow">
        <thead>
          <tr><th>{{ t('team.moved.task') }}</th><th>{{ t('team.moved.who') }}</th><th>{{ t('team.waiting.when') }}</th><th>{{ t('team.moved.reason') }}</th></tr>
        </thead>
        <tbody>
          <tr v-for="c in data.cantByThen" :key="`${c.taskId}${c.at}`">
            <td>{{ shownTitle(c.title, t) }}</td>
            <td>{{ c.person }}</td>
            <td>{{ when(c.at) }}</td>
            <td>{{ c.reason }}</td>
          </tr>
        </tbody>
      </table>
    </template>
  </section>
  <p v-else-if="failed" class="error s" role="alert">{{ t('team.waiting.failed') }} <button class="link" type="button" @click="load">{{ t('common.retry') }}</button></p>
</template>

<style scoped>
.waiting { margin-block-start: 16px; display: flex; flex-direction: column; gap: 12px; overflow-x: auto; }
.head { display: flex; flex-wrap: wrap; align-items: baseline; gap: 12px; }
.head .ch { margin: 0; }
.person { display: flex; flex-direction: column; gap: 6px; padding-block-start: 10px; border-block-start: 1px solid var(--line-soft); }
.prow { display: flex; flex-wrap: wrap; align-items: center; gap: 12px; }
.pn { font-weight: 600; color: var(--ink); text-decoration: none; }
.pn:hover { color: var(--link); }
.lvl { display: inline-flex; align-items: center; gap: 6px; margin-inline-start: auto; }
.lvl select { block-size: 32px; border: 1px solid var(--line-2); border-radius: var(--radius-sm); padding-inline: 8px; font: inherit; font-size: 13px; background: var(--surface); max-inline-size: 100%; }
.tasks { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 6px; }
.task { display: flex; flex-wrap: wrap; align-items: center; gap: 8px 12px; }
.sub { margin-block: 8px 0; }
.tbl { inline-size: 100%; border-collapse: collapse; min-inline-size: 560px; }
.tbl th { text-align: start; font-size: 12px; font-weight: 600; color: var(--muted); padding: 10px 12px; border-block-end: 1px solid var(--line); white-space: nowrap; }
.tbl td { font-size: 13px; padding: 10px 12px; border-block-end: 1px solid var(--line-soft); vertical-align: middle; }
@media (max-width: 720px) {
  .lvl { margin-inline-start: 0; }
}
</style>
