<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, reactive, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { cleanupApi, type Cleanup, type CleanupAnswer, type CleanupResult } from '../../api/cleanup'
import type { TaskPanel as Panel } from '../../api/member'
import { todayIn } from '../../lib/time'
import Icon from '../Icon.vue'
import MoveDialog from '../member/MoveDialog.vue'
import TaskPanel from '../member/TaskPanel.vue'
import CleanupPicks from './CleanupPicks.vue'
import PlanToast from './PlanToast.vue'
import { useUndo } from '../../composables/useUndo'
import type { UndoOffer } from '../../api/plan'
import ProviderChip from '../sources/ProviderChip.vue'

/**
 * The morning cleanup, opened from the morning message: the person's open tasks past their deadline, one pick each
 * (Done, Still on it, Waiting on someone, Not relevant), no free text. Ticket tasks Twenty already settled were closed
 * before this opens and are only listed. Anything left unpicked stays as it is and comes back in tomorrow's cleanup.
 * Saving applies the picks and rebuilds the plan once. A task's title opens its card (the same as on Today) in place of
 * the list; Back returns to the list with the picks kept.
 */
const emit = defineEmits<{ close: []; changed: [left: number] }>()
const { t, locale } = useI18n()

const data = ref<Cleanup | null>(null)
const failed = ref(false)
const picks = reactive<Record<string, { answer: CleanupAnswer; day?: string }>>({})
const showClosed = ref(false)
const busy = ref(false)
const error = ref(false)
const result = ref<CleanupResult | null>(null)
const openTask = ref<string | null>(null)
const moving = ref<Panel | null>(null)
const undo = useUndo({ reload: () => load() })
async function moved(title: string, offer: UndoOffer | null) {
  moving.value = null
  await load()
  undo.moved(title, offer)
}
const opened = computed(() => data.value?.tasks.find((x) => x.id === openTask.value) ?? null)

onMounted(() => {
  window.addEventListener('keydown', onKey)
  void load()
})
async function load() {
  try {
    data.value = await cleanupApi.get()
    // A task settled from its card (Done, Not relevant) leaves the list, and its pick with it.
    for (const id of Object.keys(picks)) if (!data.value.tasks.some((x) => x.id === id)) delete picks[id]
  } catch {
    failed.value = true
  }
}
onBeforeUnmount(() => window.removeEventListener('keydown', onKey))
function onKey(e: KeyboardEvent) {
  if (e.key !== 'Escape' || moving.value) return
  if (openTask.value) openTask.value = null
  else close()
}
function close() {
  if (result.value) emit('changed', result.value.skipped)
  emit('close')
}

const zone = computed(() => data.value?.timeZone ?? 'UTC')
const today = computed(() => todayIn(zone.value))
const settled = computed(() => Object.keys(picks).length)
const total = computed(() => data.value?.tasks.length ?? 0)

/** Picking the chosen answer again clears it: the task is skipped and comes back tomorrow. */
function pick(taskId: string, answer: CleanupAnswer) {
  if (picks[taskId]?.answer === answer) {
    delete picks[taskId]
    return
  }
  const days = data.value?.days ?? []
  // Still on it: the next working day. Waiting on someone: check back the working day after.
  const day = answer === 'stillOn' ? days[0] : answer === 'waiting' ? days[1] ?? days[0] : undefined
  picks[taskId] = { answer, day }
}

function dayLabel(date: string) {
  const d = new Date(`${date}T12:00:00Z`)
  const tomorrow = new Date(`${today.value}T12:00:00Z`)
  tomorrow.setUTCDate(tomorrow.getUTCDate() + 1)
  if (d.toISOString().slice(0, 10) === tomorrow.toISOString().slice(0, 10)) return t('today.cleanup.tomorrow')
  return new Intl.DateTimeFormat(locale.value, { weekday: 'short', day: 'numeric', timeZone: 'UTC' }).format(d)
}

function deadline(at: string) {
  return new Intl.DateTimeFormat(locale.value, { weekday: 'short', day: 'numeric', month: 'short', timeZone: zone.value }).format(new Date(at))
}
function daysLate(at: string) {
  const late = Math.floor((Date.parse(`${today.value}T00:00:00Z`) - Date.parse(`${todayIn(zone.value, new Date(at))}T00:00:00Z`)) / 86_400_000)
  return late <= 0 ? t('today.cleanup.lateToday') : t('today.cleanup.late', late)
}

async function save() {
  busy.value = true
  error.value = false
  try {
    result.value = await cleanupApi.apply(Object.entries(picks).map(([taskId, p]) => ({ taskId, answer: p.answer, day: p.day })))
  } catch {
    error.value = true
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div class="scrim" @click.self="close">
    <div class="dlg" role="dialog" aria-modal="true" aria-labelledby="cu-title">
      <header class="head">
        <div v-if="opened">
          <button class="back" type="button" @click="openTask = null"><Icon name="back" />{{ t('today.cleanup.back') }}</button>
          <h2 id="cu-title" class="dlg-title" dir="auto">{{ opened.title }}</h2>
        </div>
        <div v-else>
          <h2 id="cu-title" class="dlg-title">{{ t('today.cleanup.title') }}</h2>
          <p v-if="data && !result" class="s">{{ t('today.cleanup.intro', total) }}</p>
        </div>
        <button class="x" type="button" :aria-label="t('today.cleanup.close')" @click="close"><Icon name="close" /></button>
      </header>

      <p v-if="failed" class="s error" role="alert">{{ t('today.cleanup.loadFailed') }}</p>

      <div v-else-if="result" class="fin">
        <span class="tile ok"><Icon name="check" /></span>
        <p class="fin-t">{{ t('today.cleanup.settled', result.done + result.moved + result.waiting + result.dropped) }}</p>
        <p class="s">{{ [result.skipped ? t('today.cleanup.skipped', result.skipped) : '', t('today.cleanup.rebuilt')].filter(Boolean).join(' ') }}</p>
        <button class="btn pri lg" type="button" @click="close">{{ t('today.cleanup.backToToday') }}</button>
      </div>

      <div v-else-if="opened" class="card-wrap">
        <TaskPanel embedded no-actions :task-id="opened.id" :time-zone="zone" :now="null" @close="openTask = null" @changed="load" @move="moving = $event" />
      </div>
      <footer v-if="opened && data && !result" class="foot card-foot">
        <CleanupPicks :title="opened.title" :pick="picks[opened.id]" :days="data.days" :day-label="dayLabel" @answer="pick(opened.id, $event)" @day="picks[opened.id]!.day = $event" />
        <div class="buttons">
          <button class="btn" type="button" @click="openTask = null">{{ t('today.cleanup.back') }}</button>
        </div>
      </footer>

      <template v-if="data && !result && !failed">
        <div v-show="!opened && data.closed.length" class="closed">
          <button class="closed-h" type="button" :aria-expanded="showClosed" @click="showClosed = !showClosed">
            <Icon name="check" />
            <span>{{ t('today.cleanup.closedInTwenty', data.closed.length) }}</span>
            <span class="closed-more">{{ showClosed ? t('today.cleanup.hide') : t('today.cleanup.show') }}</span>
          </button>
          <ul v-if="showClosed" class="closed-list">
            <li v-for="c in data.closed" :key="c.id">{{ c.title }}</li>
          </ul>
        </div>

        <ul v-show="!opened" class="list">
          <li v-for="task in data.tasks" :key="task.id" class="row" :class="{ picked: picks[task.id] }">
            <button class="r-t" type="button" dir="auto" @click="openTask = task.id">{{ task.title }}</button>
            <div class="r-m s">
              <ProviderChip v-if="task.source" :chip="task.source" />
              <span>{{ t('today.cleanup.due', { when: deadline(task.deadlineAt) }) }}</span>
              <span class="late">{{ daysLate(task.deadlineAt) }}</span>
            </div>
            <CleanupPicks :title="task.title" :pick="picks[task.id]" :days="data.days" :day-label="dayLabel" @answer="pick(task.id, $event)" @day="picks[task.id]!.day = $event" />
          </li>
        </ul>

        <footer v-show="!opened" class="foot">
          <p class="s">
            {{ t('today.cleanup.progress', { n: settled, total }) }}<template v-if="settled < total"> · {{ t('today.cleanup.restTomorrow') }}</template>
          </p>
          <p v-if="error" class="s error" role="alert">{{ t('today.cleanup.saveFailed') }}</p>
          <div class="buttons">
            <button class="btn" type="button" @click="close">{{ t('today.cleanup.later') }}</button>
            <button class="btn pri" type="button" :disabled="busy || settled === 0" @click="save">{{ t('today.cleanup.save') }}</button>
          </div>
        </footer>
      </template>
    </div>
  </div>
  <MoveDialog v-if="moving" :panel="moving" :time-zone="zone" @close="moving = null" @moved="moved" />
  <PlanToast :toast="undo.toast.value" @close="undo.dismiss" />
</template>

<style scoped>
.scrim { position: fixed; inset: 0; z-index: 45; background: rgba(24, 24, 27, 0.45); display: flex; align-items: safe center; justify-content: center; padding: 16px; box-sizing: border-box; }
.dlg {
  background: var(--surface); border-radius: 16px; inline-size: 100%; max-inline-size: 680px; max-block-size: calc(100dvh - 32px); box-sizing: border-box;
  display: flex; flex-direction: column; box-shadow: 0 20px 48px rgba(0, 0, 0, 0.18); overflow: hidden;
}
.head { display: flex; align-items: flex-start; gap: 12px; padding: 24px 24px 12px; }
.head > div { flex: 1 1 auto; }
.dlg-title { margin: 0 0 4px; font-size: 20px; letter-spacing: -0.01em; }
.head .s { margin: 0; font-size: 13px; }
.x { display: inline-flex; align-items: center; justify-content: center; flex: none; inline-size: 32px; block-size: 32px; border: 0; border-radius: var(--radius-sm); background: transparent; color: var(--muted); cursor: pointer; }
.x:hover { background: var(--hover); color: var(--ink); }
.x :deep(svg) { inline-size: 16px; block-size: 16px; }

.closed { margin: 0 24px 8px; border-radius: 10px; background: var(--ok-bg); color: var(--ok-ink); font-size: 13px; }
.closed-h { display: flex; align-items: center; gap: 8px; inline-size: 100%; padding: 10px 12px; border: 0; background: transparent; color: inherit; font: inherit; cursor: pointer; text-align: start; }
.closed-h :deep(svg) { inline-size: 16px; block-size: 16px; flex: none; }
.closed-h span:first-of-type { flex: 1 1 auto; }
.closed-more { font-weight: 500; text-decoration: underline; }
.closed-list { margin: 0; padding: 0 12px 10px 36px; display: flex; flex-direction: column; gap: 4px; }

.list { list-style: none; margin: 0; padding: 4px 24px 12px; overflow-y: auto; display: flex; flex-direction: column; gap: 8px; }
.row { display: flex; flex-direction: column; gap: 8px; padding: 12px 14px; border: 1px solid var(--line); border-radius: var(--radius); }
.row.picked { background: var(--line-soft); }
.r-t {
  align-self: flex-start; padding: 0; border: 0; background: none; font: inherit; font-size: 14px; font-weight: 600; color: var(--ink);
  text-align: start; overflow-wrap: anywhere; cursor: pointer;
}
.r-t:hover { color: var(--accent-ink); text-decoration: underline; }
.back {
  display: inline-flex; align-items: center; gap: 4px; margin: 0 0 6px -6px; padding: 4px 6px; border: 0; border-radius: var(--radius-sm);
  background: none; color: var(--accent-ink); font: inherit; font-size: 13px; font-weight: 500; cursor: pointer;
}
.back:hover { background: var(--hover); }
.back :deep(svg) { inline-size: 16px; block-size: 16px; }
:root[dir='rtl'] .back :deep(svg) { transform: scaleX(-1); }
.card-wrap { flex: 1 1 auto; overflow-y: auto; padding: 0 24px 24px; }
.r-m { display: flex; flex-wrap: wrap; align-items: center; gap: 4px 10px; }
.late { color: var(--risk-ink); font-weight: 500; }

.foot { display: flex; align-items: center; flex-wrap: wrap; gap: 8px 12px; padding: 14px 24px 20px; border-block-start: 1px solid var(--line); }
.foot .s { margin: 0; flex: 1 1 auto; font-size: 13px; }
.card-foot { flex-direction: column; align-items: stretch; gap: 12px; }
.card-foot .buttons { justify-content: flex-end; }
.buttons { display: flex; gap: 8px; }
.buttons .btn { block-size: 40px; padding-inline: 16px; }
.error { color: var(--danger-ink); }

.fin { display: flex; flex-direction: column; align-items: center; gap: 8px; padding: 24px 24px 32px; text-align: center; }
.fin .tile { inline-size: 48px; block-size: 48px; border-radius: 999px; }
.fin .tile :deep(svg) { inline-size: 24px; block-size: 24px; }
.fin-t { margin: 8px 0 0; font-size: 16px; font-weight: 600; }
.fin .s { margin: 0 0 12px; font-size: 13px; }

@media (max-width: 720px) {
  .scrim { padding: 0; align-items: stretch; }
  .dlg { max-inline-size: none; max-block-size: none; block-size: 100dvh; border-radius: 0; }
  .head { padding: 16px 16px 8px; }
  .closed { margin-inline: 16px; }
  .list { padding-inline: 16px; flex: 1 1 auto; }
  .card-wrap { padding: 0 16px 16px; }
  .foot { padding: 12px 16px calc(12px + env(safe-area-inset-bottom)); }
  .buttons { inline-size: 100%; }
  .buttons .btn { flex: 1 1 0; }
}
</style>
