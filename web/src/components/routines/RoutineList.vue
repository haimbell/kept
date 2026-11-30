<script setup lang="ts">
import { ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { routinesApi, type Routine } from '../../api/routines'
import { formatEffort } from '../../lib/effort'
import { cadenceLine, cycleChip, dueDate, leadLine } from '../../lib/routines'

/**
 * Routines with how their latest cycles went (done, done late, overdue), so a manager sees at a glance whether this
 * month's invoices went out. Whoever set one up, the owner's managers and admins may pause, resume or stop it here;
 * the person a manager gave it to sees it but can't remove it. Used on the Person page (a manager's view of someone) and on your own week.
 */
const props = defineProps<{ routines: Routine[]; /** The person's name, on the Person page. */ personName?: string }>()
const emit = defineEmits<{ changed: [] }>()
const { t, locale } = useI18n()
const busy = ref<string | null>(null)
const error = ref<Record<string, string>>({})

const stateChip = (r: Routine) => (r.state === 'active' ? 'ok' : r.state === 'declined' ? 'warn' : '')
const stateText = (r: Routine) => (r.state === 'proposed' && props.personName ? t('routines.waitingFor', { name: props.personName }) : t(`routines.state.${r.state}`))
const detail = (r: Routine) =>
  [cadenceLine(r, t, locale.value), t('routines.each', { effort: formatEffort((r.ownerEffortMinutes ?? r.effortMinutes) * 60, locale.value) }), leadLine(r.leadDays, t)].join(' · ')

async function act(r: Routine, action: 'pause' | 'resume' | 'stop') {
  if (action === 'stop' && typeof window !== 'undefined' && !window.confirm(t('routines.stopConfirm', { title: r.title }))) return
  busy.value = r.id
  delete error.value[r.id]
  try {
    await routinesApi[action](r.id)
    emit('changed')
  } catch {
    error.value[r.id] = t('routines.failed')
  } finally {
    busy.value = null
  }
}
</script>

<template>
  <ul class="routines">
    <li v-for="r in routines" :key="r.id">
      <div class="head">
        <span class="t">{{ r.title }}</span>
        <span class="chip" :class="stateChip(r)">{{ stateText(r) }}</span>
      </div>
      <span class="s">{{ detail(r) }}<template v-if="r.from && !personName"> · {{ t('routines.from', { name: r.from }) }}</template></span>
      <div class="cycles">
        <span v-if="r.nextDue && r.state !== 'declined'" class="s next">{{ t('routines.nextDue', { date: dueDate(r.nextDue, locale) }) }}</span>
        <span v-for="c in r.cycles" :key="c.cycle" class="chip" :class="cycleChip(c, r.cadence === 'weekly', locale).cls"
          :title="t('routines.cycle', { date: dueDate(c.due, locale), outcome: t(`routines.outcome.${c.outcome}`) })">
          {{ cycleChip(c, r.cadence === 'weekly', locale).label }} · {{ t(`routines.outcome.${c.outcome}`) }}
        </span>
        <span v-if="!r.cycles.length" class="s">{{ t('routines.noCycles') }}</span>
      </div>
      <div v-if="r.canChange && r.state !== 'stopped'" class="acts">
        <button v-if="r.state === 'active' || r.state === 'proposed'" class="btn sm" type="button" :disabled="busy === r.id" @click="act(r, 'pause')">{{ t('routines.pause') }}</button>
        <button v-if="r.state === 'paused'" class="btn sm" type="button" :disabled="busy === r.id" @click="act(r, 'resume')">{{ t('routines.resume') }}</button>
        <button class="btn sm danger" type="button" :disabled="busy === r.id" @click="act(r, 'stop')">{{ t('routines.stop') }}</button>
        <span v-if="error[r.id]" class="error s" role="alert">{{ error[r.id] }}</span>
      </div>
      <span v-else-if="r.from && !r.canChange" class="s">{{ t('routines.onlyCreator', { name: r.from }) }}</span>
    </li>
  </ul>
</template>

<style scoped>
.routines { list-style: none; margin: 0; padding: 0; }
.routines li { display: flex; flex-direction: column; gap: 6px; padding: 10px 0; border-block-start: 1px solid var(--grid); }
.routines li:first-child { border-block-start: 0; padding-block-start: 0; }
.head { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 8px; }
.head .t { font-size: 13px; }
.cycles { display: flex; flex-wrap: wrap; align-items: center; gap: 6px; }
.next { margin-inline-end: 4px; }
.acts { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; }
</style>
