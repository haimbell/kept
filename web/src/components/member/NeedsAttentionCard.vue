<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { AttentionList, AttentionTask } from '../../api/member'
import { formatEffort } from '../../lib/effort'
import { formatSlot } from '../../lib/moveSlots'
import { formatMinutes, formatTime, todayIn } from '../../lib/time'

/** Today's "Needs attention" card: the top three items, each linking to the full list. */
const props = defineProps<{ list: AttentionList; timeZone: string; now: string }>()
const { t, locale } = useI18n()

const when = (i: string) => (todayIn(props.timeZone, new Date(i)) === todayIn(props.timeZone) ? t('task.todayAt', { time: formatTime(i, props.timeZone, locale.value) }) : formatSlot(i, props.timeZone, locale.value))
const source = (task: AttentionTask) => (task.trigger ? t(task.trigger.source === 'webhook' ? 'calendar.source.webhook' : task.trigger.source === 'slack' ? 'calendar.source.slack' : 'calendar.source.email') : null)

function left(task: AttentionTask) {
  const at = task.targetAt ?? task.deadlineAt
  if (!at) return null
  const minutes = Math.round((Date.parse(at) - Date.parse(props.now)) / 60_000)
  return minutes > 0 ? t('attention.left', { duration: formatMinutes(minutes, locale.value) }) : t('attention.overdue')
}

const items = computed(() =>
  [
    ...props.list.unassigned.map((u) => ({
      key: `u:${u.task.id}`, chip: t('attention.unassigned'), warn: true, source: source(u.task), title: u.task.title,
      line: [u.task.policy ? t('attention.within', { target: formatMinutes(u.task.policy.targetMinutes, locale.value) }) : null, left(u.task)].filter(Boolean).join(' · '),
    })),
    ...props.list.toAccept.map((a) => ({
      key: `a:${a.task.id}`, chip: t('attention.toAccept'), warn: false, source: a.from ? t('calendar.source.person', { name: a.from }) : null, title: a.task.title,
      line: [t('attention.about', { effort: formatEffort(a.task.managerEffortSeconds ?? a.task.effectiveEffortSeconds, locale.value) }), t(`add.horizons.${a.task.horizon}`)].join(' · '),
    })),
    ...props.list.missed.map((m) => ({
      key: `m:${m.commitmentId}`, chip: t('attention.missed'), warn: true, source: source(m.task), title: m.task.title,
      line: `${t('attention.wasDue', { when: when(m.dueAt) })} · ${t('attention.whenInstead')}`,
    })),
    ...props.list.team.map((e) => ({
      key: `t:${e.planEventId}`, chip: t(e.kind === 'missed' ? 'attention.teamMissed' : 'attention.pastWindow'), warn: true, source: e.person, title: e.taskTitle,
      line: e.reasonCode ? t(`task.reasons.${e.reasonCode}`) : (e.reason ?? ''),
    })),
  ].slice(0, 3),
)
</script>

<template>
  <div class="card attn">
    <p class="ch">{{ t('attention.title') }}</p>
    <RouterLink v-for="item in items" :key="item.key" class="item" :to="{ name: 'attention' }">
      <span class="chips"><span class="chip" :class="{ warn: item.warn }">{{ item.chip }}</span><span v-if="item.source" class="sr">{{ item.source }}</span></span>
      <span class="t">{{ item.title }}</span>
      <span v-if="item.line" class="s">{{ item.line }}</span>
    </RouterLink>
    <p v-if="items.length === 0" class="s">{{ t('attention.nothing') }}</p>
  </div>
</template>

<style scoped>
.attn { padding-block-end: 4px; }
.attn > .s { margin: 0 0 12px; }
</style>
