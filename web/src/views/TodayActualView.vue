<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import DayCalendar from '../components/DayCalendar.vue'
import { useDay } from '../composables/useDay'
import { dayItems } from '../lib/planCalendar'
import { directionOf } from '../i18n'
import { addDays, formatDay, formatMinutes } from '../lib/time'

/** Today · actual time (design: MainActual): the same day with its shoulders drawn, the summary and "Shoulders today". */
const { t, locale } = useI18n()
const { date, day, failed, load, now } = useDay()
const items = computed(() => (day.value ? dayItems(day.value, { shoulders: true }) : []))
const fmt = (m: number) => formatMinutes(m, locale.value)
const rtl = computed(() => directionOf(locale.value) === 'rtl')
</script>

<template>
  <div class="top">
    <h1 class="h1">{{ t('today.title') }}</h1>
    <span class="muted">{{ formatDay(date, locale) }}</span>
    <div class="chips">
      <RouterLink class="btn sm" :to="{ query: { date: addDays(date, -1) } }" :aria-label="t('today.previousDay')">{{ rtl ? '›' : '‹' }}</RouterLink>
      <RouterLink class="btn sm" :to="{ query: { date: addDays(date, 1) } }" :aria-label="t('today.nextDay')">{{ rtl ? '‹' : '›' }}</RouterLink>
    </div>
    <div class="seg" role="group" :aria-label="t('today.view')">
      <RouterLink :to="{ name: 'today', query: { date: $route.query.date } }">{{ t('today.planned') }}</RouterLink>
      <RouterLink :to="{ name: 'today-actual', query: { date: $route.query.date } }" class="on" aria-current="page">{{ t('today.actual') }}</RouterLink>
    </div>
  </div>

  <p v-if="failed" class="card error" role="alert">{{ t('today.failed') }} <button class="link" type="button" @click="load">{{ t('common.retry') }}</button></p>
  <div v-else-if="day" class="layout">
    <section class="card primary" :aria-label="t('calendar.labelActual')" style="padding-block: 20px 16px; padding-inline: 12px 20px">
      <div class="sum">
        <div><div class="s">{{ t('today.looksLike') }}</div><div class="big">{{ fmt(day.summary.plannedMinutes) }}</div></div>
        <div><div class="s">{{ t('today.actuallyTakes') }}</div><div class="big" style="color: var(--risk-ink)">{{ fmt(day.summary.actualMinutes) }}</div></div>
        <div class="s" style="max-inline-size: 360px">{{ t('today.shouldersLine', { minutes: fmt(day.summary.shoulderMinutes), switches: day.summary.switchCount }) }}</div>
      </div>
      <DayCalendar :day-start="day.dayStart" :time-zone="day.timeZone" :items="items" :now="now" :working-hours="day.workingHours" :hour-height="80"
        :label="t('calendar.labelActual')" :legend-items="['client', 'internal', 'deadline', 'focus', 'constant', 'free', 'shoulder']" />
    </section>
    <aside class="aside">
      <div class="card">
        <p class="ch">{{ t('today.shouldersTitle') }}</p>
        <div class="kv"><span class="muted">{{ t('today.contextSwitches') }}</span><span>{{ t('today.switchesValue', { count: day.summary.switchCount, duration: fmt(day.summary.switchMinutes) }) }}</span></div>
        <div class="kv"><span class="muted">{{ t('today.prepBefore') }}</span><span>{{ fmt(day.summary.prepMinutes) }}</span></div>
        <div class="kv"><span class="muted">{{ t('today.wrapUpAfter') }}</span><span>{{ fmt(day.summary.wrapUpMinutes) }}</span></div>
        <div class="s" style="margin-block-start: 10px">{{ t('today.learned') }}</div>
      </div>
      <div class="card">
        <p class="ch">{{ t('today.whyTitle') }}</p>
        <div class="s">{{ t('today.why') }}</div>
      </div>
    </aside>
  </div>
  <p v-else class="muted">{{ t('common.loading') }}</p>
</template>
