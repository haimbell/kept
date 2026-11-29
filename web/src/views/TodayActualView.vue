<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute } from 'vue-router'
import DayCalendar from '../components/DayCalendar.vue'
import Icon from '../components/Icon.vue'
import TodayMore from '../components/today/TodayMore.vue'
import { canSpeak, daySpeech, speak } from '../lib/readAloud'
import { useDay } from '../composables/useDay'
import { dayItems } from '../lib/planCalendar'
import { directionOf } from '../i18n'
import { addDays, formatDay, formatMinutes } from '../lib/time'

/**
 * Today · actual time (design: MainActual): the same day with its shoulders drawn, the summary and "Shoulders today".
 * Turned on from the day's More menu; the "Actual time ×" chip by the date (or the same menu item) turns it off.
 */
const { t, locale } = useI18n()
const { date, day, failed, load, now, isToday } = useDay()
const items = computed(() => (day.value ? dayItems(day.value, { shoulders: true }) : []))
const fmt = (m: number) => formatMinutes(m, locale.value)
const rtl = computed(() => directionOf(locale.value) === 'rtl')
const route = useRoute()
const dateQuery = computed(() => (typeof route.query.date === 'string' ? { date: route.query.date } : {}) as { date?: string })
function readAloud() {
  if (day.value) speak(daySpeech(day.value, t, locale.value, now.value), locale.value)
}
</script>

<template>
  <div class="top">
    <h1 class="h1">{{ isToday ? t('today.heading', { date: formatDay(date, locale) }) : formatDay(date, locale) }}</h1>
    <div class="chips day-nav">
      <RouterLink class="btn sm" :to="{ query: { date: addDays(date, -1) } }" :aria-label="t('today.previousDay')">{{ rtl ? '›' : '‹' }}</RouterLink>
      <RouterLink class="btn sm" :to="{ query: { date: addDays(date, 1) } }" :aria-label="t('today.nextDay')">{{ rtl ? '‹' : '›' }}</RouterLink>
      <RouterLink v-if="!isToday" class="btn sm" :to="{ query: {} }" :aria-label="t('today.goToday')">{{ t('today.title') }}</RouterLink>
    </div>
    <RouterLink class="chip accent actual-chip" :to="{ name: 'today', query: dateQuery }" :aria-label="t('today.actualOff')" :title="t('today.actualOff')">
      <Icon name="clock" />{{ t('today.actual') }}<Icon name="close" :stroke="2.2" />
    </RouterLink>
    <div class="spacer"></div>
    <TodayMore actual :date="dateQuery.date" :can-read="canSpeak()" @read="readAloud" />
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

<style scoped>
.actual-chip { gap: 6px; block-size: 28px; padding-inline: 10px 8px; }
.actual-chip:hover { background: var(--accent-line); color: var(--accent-ink); }
.actual-chip svg { inline-size: 14px; block-size: 14px; flex: none; }
@media (max-width: 720px) {
  .top .h1 { flex: 1 1 100%; font-size: 22px; }
  .day-nav .btn { min-inline-size: 44px; block-size: 44px; justify-content: center; }
}
</style>
