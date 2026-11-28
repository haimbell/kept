<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { tasksApi } from '../api/tasks'
import DayCalendar from '../components/DayCalendar.vue'
import Icon from '../components/Icon.vue'
import { useDay } from '../composables/useDay'
import { dayItems } from '../lib/planCalendar'
import { addDays, formatDay, formatMinutes, formatTime, minutesFrom } from '../lib/time'

/**
 * Today (design: Main). The day is a calendar, never a list. Slice A finishes this screen to the full design
 * (task panel, needs-attention card, add, read aloud) on top of DayCalendar.
 */
const { t, locale } = useI18n()
const { date, day, failed, load, now } = useDay()

const items = computed(() => (day.value ? dayItems(day.value) : []))
const nowBlock = computed(() => (day.value?.now && day.value.now.kind !== 'free' ? day.value.now : null))
const nowTask = computed(() => day.value?.blocks.find((b) => b.id === nowBlock.value?.id)?.task ?? null)
const fmt = (m: number) => formatMinutes(m, locale.value)

async function markDone() {
  if (!nowTask.value) return
  await tasksApi.setStatus(nowTask.value.id, 'done')
  await load()
}
</script>

<template>
  <div class="top">
    <h1 class="h1">{{ t('today.title') }}</h1>
    <span class="muted">{{ formatDay(date, locale) }}</span>
    <div class="chips">
      <RouterLink class="btn sm" :to="{ query: { date: addDays(date, -1) } }" :aria-label="t('today.previousDay')">‹</RouterLink>
      <RouterLink class="btn sm" :to="{ query: { date: addDays(date, 1) } }" :aria-label="t('today.nextDay')">›</RouterLink>
    </div>
    <div class="seg" role="group" :aria-label="t('today.view')">
      <RouterLink :to="{ name: 'today', query: $route.query }">{{ t('today.planned') }}</RouterLink>
      <RouterLink :to="{ name: 'today-actual', query: $route.query }">{{ t('today.actual') }}</RouterLink>
    </div>
    <div class="spacer"></div>
    <RouterLink class="search" :to="{ name: 'search' }"><Icon name="search" />{{ t('common.search') }}<span class="kbd">{{ t('common.searchKey') }}</span></RouterLink>
  </div>

  <p v-if="failed" class="card error" role="alert">{{ t('today.failed') }} <button class="link" type="button" @click="load">{{ t('common.retry') }}</button></p>
  <div v-else-if="day" class="layout">
    <section class="card primary" :aria-label="t('calendar.label')" style="padding-block: 24px 16px; padding-inline: 12px 20px">
      <DayCalendar :day-start="day.dayStart" :time-zone="day.timeZone" :items="items" :now="now" :working-hours="day.workingHours">
        <template #legend>
          <span style="color: var(--ink-2)">{{ t('today.shouldersHidden') }} · <RouterLink :to="{ name: 'today-actual', query: $route.query }">{{ t('today.seeActual') }}</RouterLink></span>
        </template>
      </DayCalendar>
    </section>
    <aside class="aside">
      <div v-if="nowBlock" class="card">
        <p class="ch">{{ t('today.nowCard') }}</p>
        <div class="t" style="font-size: 16px">{{ nowBlock.title }}</div>
        <div class="s" style="margin-block-end: 12px">
          {{ t('today.until', { time: formatTime(nowBlock.end, day.timeZone, locale), left: fmt(minutesFrom(now ?? nowBlock.start, nowBlock.end)) }) }}
        </div>
        <div v-if="nowTask" class="chips"><button class="btn sm pri" type="button" @click="markDone">{{ t('today.done') }}</button></div>
      </div>
      <div class="card">
        <p class="ch">{{ t('today.summary') }}</p>
        <div class="kv"><span class="muted">{{ t('today.plannedTotal') }}</span><span>{{ fmt(day.summary.plannedMinutes) }}</span></div>
        <div class="kv"><span class="muted">{{ t('today.actualTotal') }}</span><span>{{ fmt(day.summary.actualMinutes) }}</span></div>
        <div class="kv"><span class="muted">{{ t('today.freeTotal') }}</span><span>{{ fmt(day.summary.freeMinutes) }}</span></div>
        <div v-if="day.summary.constantMinutes > 0" class="kv"><span class="muted">{{ t('today.constantsTotal') }}</span><span>{{ t('today.roomKept') }}</span></div>
      </div>
    </aside>
  </div>
  <p v-else class="muted">{{ t('common.loading') }}</p>
</template>
