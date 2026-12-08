<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import type { CleanupAnswer } from '../../api/cleanup'

/**
 * One task's picks in the morning cleanup: Done, Still on it, Waiting on someone, Not relevant; for the two that go on,
 * the working days to pick from (a new day, or when to check back). Used on each row and under an open task card.
 */
defineProps<{ title: string; pick?: { answer: CleanupAnswer; day?: string }; days: string[]; dayLabel: (date: string) => string }>()
const emit = defineEmits<{ answer: [answer: CleanupAnswer]; day: [date: string] }>()
const { t } = useI18n()
const answers: CleanupAnswer[] = ['done', 'stillOn', 'waiting', 'notRelevant']
</script>

<template>
  <div class="answers" role="group" :aria-label="t('today.cleanup.answerFor', { title })">
    <button v-for="a in answers" :key="a" type="button" class="ans" :class="a" :aria-pressed="pick?.answer === a" @click="emit('answer', a)">
      {{ t(`today.cleanup.answers.${a}`) }}
    </button>
  </div>
  <div v-if="pick?.day" class="days" role="group" :aria-label="pick.answer === 'waiting' ? t('today.cleanup.checkBack') : t('today.cleanup.newDay')">
    <span class="days-l s">{{ pick.answer === 'waiting' ? t('today.cleanup.checkBack') : t('today.cleanup.newDay') }}</span>
    <button v-for="d in days" :key="d" type="button" class="day" :aria-pressed="pick.day === d" @click="emit('day', d)">{{ dayLabel(d) }}</button>
  </div>
</template>

<style scoped>
.answers { display: flex; flex-wrap: wrap; gap: 6px; }
.ans, .day {
  block-size: 32px; padding-inline: 12px; border: 1px solid var(--line-2); border-radius: 999px; background: var(--surface); color: var(--ink-2);
  font: inherit; font-size: 13px; font-weight: 500; cursor: pointer;
}
.ans:hover, .day:hover { border-color: var(--accent-line); color: var(--ink); }
.ans[aria-pressed='true'], .day[aria-pressed='true'] { background: var(--accent); border-color: var(--accent); color: var(--on-accent); }
.ans.done[aria-pressed='true'] { background: var(--ok); border-color: var(--ok); }
.ans.notRelevant[aria-pressed='true'] { background: var(--muted); border-color: var(--muted); }
.days { display: flex; flex-wrap: wrap; align-items: center; gap: 6px; padding-block-start: 2px; }
.days-l { margin-inline-end: 2px; }
.day { block-size: 28px; padding-inline: 10px; font-size: 12px; }
@media (max-width: 720px) {
  .answers { display: grid; grid-template-columns: 1fr 1fr; }
}
</style>
