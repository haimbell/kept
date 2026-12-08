<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import AttentionStrip from '../components/attention/AttentionStrip.vue'
import AllWork from '../components/today/AllWork.vue'
import DayPlan from '../components/today/DayPlan.vue'
import MorningLine from '../components/today/MorningLine.vue'
import WeekPlan from '../components/today/WeekPlan.vue'
import { useAttention } from '../composables/useAttention'
import { modeQuery, todayMode, type TodayMode } from '../lib/todayView'
import { useLive } from '../lib/live'
import { currentUser } from '../session'

/**
 * Today (design: D · Today only), the one main page: the day's plan or, with ?view=week&start=, the week's, or with
 * ?view=all all your work as a table (design: TasksTable), switched by the Day/Week/All work control; above each, the morning message (once, until dismissed) and the strip of what needs the
 * person before it fits. The mode and dates live in
 * the URL, so a link opens the same view. When the strip changes something the plan reloads, and the other way round.
 */
const { t } = useI18n()
const route = useRoute()
const router = useRouter()
const mode = computed(() => todayMode(route.query))
const plan = ref<{ reload: () => unknown } | null>(null)
const views = { day: DayPlan, week: WeekPlan, all: AllWork }
const attention = useAttention()
onMounted(attention.load)
attention.changed(() => void plan.value?.reload())
// The strip follows what can put something in it; the plan under it follows its own (DayPlan, WeekPlan).
useLive(['attention', 'plan', 'incoming'], attention.load, { person: () => currentUser.value?.id })

function switchTo(next: TodayMode) {
  if (next !== mode.value) void router.push({ name: 'today', query: modeQuery(route.query, next) })
}
</script>

<template>
  <component :is="views[mode]" ref="plan" :key="mode" @changed="attention.load()">
    <template #toggle>
      <div class="seg mode" role="group" :aria-label="t('today.mode')">
        <button type="button" :aria-pressed="mode === 'day'" @click="switchTo('day')">{{ t('today.day') }}</button>
        <button type="button" :aria-pressed="mode === 'week'" @click="switchTo('week')">{{ t('today.week') }}</button>
        <button type="button" :aria-pressed="mode === 'all'" @click="switchTo('all')">{{ t('today.all') }}</button>
      </div>
    </template>
    <template #attention>
      <MorningLine @changed="attention.load(); plan?.reload()" />
      <AttentionStrip :a="attention" />
    </template>
  </component>
</template>

<style scoped>
.mode button { block-size: 36px; padding-inline: 16px; }
@media (max-width: 720px) {
  .mode button { padding-inline: 12px; }
}
</style>
