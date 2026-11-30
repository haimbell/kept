<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { DayView } from '../../api/plan'
import { allDayEvents } from '../../lib/allDay'
import AllDayChip from './AllDayChip.vue'

/**
 * A day's all-day events above its hour grid (Today's day view, and each day's header in the week): birthdays,
 * holidays, out of office. Each is an AllDayChip that says whether it blocks the day and lets the person change that.
 * Compact (the week) drops the visible "All day" label and uses small chips. Nothing renders when there are none.
 */
const props = defineProps<{ day: Pick<DayView, 'events'>; compact?: boolean }>()
const emit = defineEmits<{ changed: [] }>()
const { t } = useI18n()
const events = computed(() => allDayEvents(props.day))
</script>

<template>
  <div v-if="events.length" class="allday" :class="{ compact }" role="group" :aria-label="t('allDay.label')">
    <span v-if="!compact" class="allday-l">{{ t('allDay.label') }}</span>
    <AllDayChip v-for="e in events" :key="e.id" :event="e" :compact="compact" @changed="emit('changed')" />
  </div>
</template>

<style scoped>
.allday { display: flex; flex-wrap: wrap; align-items: center; gap: 6px; margin-block-end: 12px; }
.allday.compact { flex-direction: column; align-items: stretch; gap: 4px; margin: 0; }
.allday-l { font-size: 12px; font-weight: 600; color: var(--muted); margin-inline-end: 4px; }
</style>
