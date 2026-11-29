<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiError } from '../api/http'
import { memberApi, type AttentionList, type AttentionTask, type FitSummary } from '../api/member'
import { formatEffort } from '../lib/effort'
import { parseEffort } from '../lib/duration'
import { formatSlot, fromLocalInput } from '../lib/moveSlots'
import { formatMinutes, formatTime, todayIn } from '../lib/time'
import { currentUser } from '../session'

/**
 * Needs attention (design: Attention): unassigned missions to claim (first claim wins, with room in the window),
 * tasks to accept with your own estimate and time, missed commitments ("what happened, and when instead?"),
 * and for managers, their team's moves past the window.
 */
const { t, locale } = useI18n()
const zone = computed(() => currentUser.value?.timeZone ?? Intl.DateTimeFormat().resolvedOptions().timeZone)
const list = ref<AttentionList | null>(null)
const failed = ref(false)
const now = ref(new Date().toISOString())
const showHandled = ref(false)
const busy = ref<string | null>(null)
const messages = reactive<Record<string, string>>({})

async function load() {
  try {
    const next = await memberApi.attention()
    for (const a of next.toAccept) acceptForm(a.task.id, a.fit, a.task.managerEffortSeconds ?? a.task.effectiveEffortSeconds)
    for (const m of next.missed) missedForm(m.commitmentId, m.fit)
    list.value = next
    now.value = new Date().toISOString()
    failed.value = false
  } catch {
    failed.value = true
  }
}
onMounted(load)

const fmt = (m: number) => formatMinutes(m, locale.value)
const time = (i: string) => formatTime(i, zone.value, locale.value)
const when = (i: string) => (todayIn(zone.value, new Date(i)) === todayIn(zone.value) ? t('task.todayAt', { time: time(i) }) : formatSlot(i, zone.value, locale.value))
const count = computed(() => (list.value ? list.value.unassigned.length + list.value.toAccept.length + list.value.missed.length + list.value.team.length : 0))

function minutesTo(at: string | null) {
  return at ? Math.round((Date.parse(at) - Date.parse(now.value)) / 60_000) : null
}
function policyLine(task: AttentionTask) {
  const p = task.policy
  return p ? t('attention.policyLine', { name: p.name, target: fmt(p.targetMinutes), deadline: fmt(p.deadlineMinutes) }) : null
}
function fitLine(fit: FitSummary | null) {
  if (!fit) return null
  if (!fit.fits || !fit.placement[0]) return t('attention.noRoom')
  const moves = fit.moves.filter((m) => m.title && m.after[0]).slice(0, 2).map((m) => t('attention.wouldMove', { title: m.title!, when: when(m.after[0]!.start) }))
  const unnamed = fit.moves.length - moves.length
  if (fit.moves.length === 0) return t('attention.fitsClean', { when: when(fit.placement[0].start) })
  return [t('attention.couldTake', { when: when(fit.placement[0].start) }), ...moves, unnamed > 0 ? t('attention.moreMoves', { n: unnamed }, unnamed) : ''].filter(Boolean).join(' ')
}

async function run(key: string, action: () => Promise<unknown>, onError?: (e: unknown) => string) {
  busy.value = key
  delete messages[key]
  try {
    await action()
    await load()
  } catch (e) {
    messages[key] = onError?.(e) ?? t('attention.failed')
  } finally {
    busy.value = null
  }
}

// ---- Unassigned ----
function claim(id: string) {
  return run(`u:${id}`, () => memberApi.claim(id), (e) => {
    if (e instanceof ApiError && e.status === 409) {
      void load()
      return t('attention.claimConflict')
    }
    return t('attention.failed')
  })
}

// ---- To accept: your estimate, when, or another time ----
const accept = reactive<Record<string, { estimate: string; when: string; custom: string; proposing: boolean }>>({})
function acceptForm(id: string, fit: FitSummary | null, effortSeconds: number) {
  return (accept[id] ??= { estimate: formatEffort(effortSeconds, locale.value), when: fit?.placement.at(-1)?.end ?? '', custom: '', proposing: !fit?.placement.length })
}
function commit(id: string) {
  const f = accept[id]!
  const seconds = parseEffort(f.estimate)
  if (seconds === null) {
    messages[`a:${id}`] = t('add.effortUnclear')
    return
  }
  const due = f.proposing ? (f.custom ? fromLocalInput(f.custom, zone.value) : '') : f.when
  if (!due) return
  return run(`a:${id}`, () => memberApi.commit(id, due, seconds))
}

// ---- Missed: what happened, when instead ----
const missed = reactive<Record<string, { note: string; when: string; custom: string }>>({})
function missedForm(id: string, fit: FitSummary | null) {
  return (missed[id] ??= { note: '', when: fit?.placement.at(-1)?.end ?? 'custom', custom: '' })
}
function missedDue(id: string) {
  const f = missed[id]!
  return f.when === 'custom' ? (f.custom ? fromLocalInput(f.custom, zone.value) : '') : f.when
}
function pastWindow(item: AttentionList['missed'][number]) {
  const due = missedDue(item.commitmentId)
  const windowEnd = item.task.deadlineAt ?? item.dueAt
  return !!due && Date.parse(due) > Date.parse(windowEnd)
}
function reschedule(item: AttentionList['missed'][number]) {
  const due = missedDue(item.commitmentId)
  if (!due) return
  return run(`m:${item.commitmentId}`, () => memberApi.reschedule(item.commitmentId, due, missed[item.commitmentId]!.note.trim() || undefined), (e) =>
    e instanceof ApiError && e.status === 400 ? Object.values(e.fieldErrors)[0]?.[0] ?? t('attention.failed') : t('attention.failed'))
}
</script>

<template>
  <div class="wrap">
    <div class="top">
      <h1 class="h1">{{ t('attention.title') }}</h1>
      <span v-if="list" class="muted">{{ t('attention.count', { n: count }, count) }}</span>
    </div>

    <p v-if="failed" class="card error" role="alert">{{ t('attention.loadFailed') }} <button class="link" type="button" @click="load">{{ t('common.retry') }}</button></p>
    <p v-else-if="!list" class="muted">{{ t('common.loading') }}</p>
    <template v-else>
      <p v-if="count === 0" class="card empty">{{ t('attention.nothing') }}</p>

      <template v-if="list.unassigned.length">
        <p class="sec first">{{ t('attention.unassigned') }}</p>
        <article v-for="u in list.unassigned" :key="u.task.id" class="card item-card" :class="{ urgent: (minutesTo(u.task.targetAt) ?? 1e9) < 120 }">
          <div class="line">
            <span class="chip warn">{{ t('attention.unassignedMission') }}</span>
            <span v-if="minutesTo(u.task.targetAt ?? u.task.deadlineAt) !== null" class="chip warn">
              {{ minutesTo(u.task.targetAt ?? u.task.deadlineAt)! > 0 ? t('attention.toTarget', { duration: fmt(minutesTo(u.task.targetAt ?? u.task.deadlineAt)!) }) : t('attention.overdue') }}
            </span>
            <span v-if="policyLine(u.task)" class="s">{{ policyLine(u.task) }}</span>
          </div>
          <div class="t big-t">{{ u.task.title }}</div>
          <div v-if="fitLine(u.fit)" class="s">{{ fitLine(u.fit) }}</div>
          <div class="line">
            <button class="btn pri" type="button" :disabled="busy === `u:${u.task.id}` || (u.fit !== null && !u.fit.fits)" @click="claim(u.task.id)">
              {{ u.fit?.fits && u.fit.placement[0] ? t('attention.takeAt', { time: when(u.fit.placement[0].start) }) : t('attention.take') }}
            </button>
            <button class="btn" type="button" :disabled="busy === `u:${u.task.id}`" @click="run(`u:${u.task.id}`, () => memberApi.dismiss({ workItemId: u.task.id }))">{{ t('attention.notMe') }}</button>
            <span v-if="messages[`u:${u.task.id}`]" class="error s" role="alert">{{ messages[`u:${u.task.id}`] }}</span>
          </div>
        </article>
      </template>

      <template v-if="list.toAccept.length">
        <p class="sec">{{ t('attention.toAccept') }}</p>
        <article v-for="a in list.toAccept" :key="a.task.id" class="card item-card">
          <div class="line">
            <span v-if="a.from" class="chip">{{ t('calendar.source.person', { name: a.from }) }}</span>
            <span class="chip">{{ t(`add.horizons.${a.task.horizon}`) }} · {{ t('calendar.rank', { rank: a.task.rank }) }}</span>
          </div>
          <div class="t big-t">{{ a.task.title }}</div>
          <div class="s">
            {{ a.task.managerEffortSeconds && a.from ? t('attention.theirEstimate', { name: a.from, effort: formatEffort(a.task.managerEffortSeconds, locale) }) : '' }}
            {{ fitLine(a.fit) }}
          </div>
          <div v-for="f in [accept[a.task.id]!]" :key="a.task.id" class="line bottom">
            <label class="fld">{{ t('attention.yourEstimate') }}<input v-model="f.estimate" type="text" class="w-est" /></label>
            <label v-if="!f.proposing" class="fld">
              {{ t('attention.when') }}
              <select v-model="f.when" class="w-when"><option v-for="p in a.fit?.placement.slice(-1) ?? []" :key="p.end" :value="p.end">{{ when(a.fit!.placement[0]!.start) }}</option></select>
            </label>
            <label v-else class="fld">{{ t('attention.byWhen') }}<input v-model="f.custom" type="datetime-local" class="w-when" /></label>
            <button class="btn pri" type="button" :disabled="busy === `a:${a.task.id}`" @click="commit(a.task.id)">{{ t('attention.accept') }}</button>
            <button v-if="!f.proposing" class="btn" type="button" @click="f.proposing = true">{{ t('attention.propose') }}</button>
            <button class="btn" type="button" :disabled="busy === `a:${a.task.id}`" @click="run(`a:${a.task.id}`, () => memberApi.decline(a.task.id))">{{ t('attention.decline') }}</button>
          </div>
          <span v-if="messages[`a:${a.task.id}`]" class="error s" role="alert">{{ messages[`a:${a.task.id}`] }}</span>
        </article>
      </template>

      <template v-if="list.missed.length">
        <p class="sec">{{ t('attention.missed') }}</p>
        <article v-for="m in list.missed" :key="m.commitmentId" class="card item-card">
          <div class="line">
            <span class="chip warn">{{ t('attention.missed') }}</span>
            <span class="s">{{ [t('attention.wasDue', { when: when(m.dueAt) }), m.task.policy?.name].filter(Boolean).join(' · ') }}</span>
          </div>
          <div class="t big-t">{{ m.task.title }}</div>
          <div v-for="f in [missed[m.commitmentId]!]" :key="m.commitmentId" class="line bottom">
            <label class="fld grow">{{ t('attention.whatHappened') }}<input v-model="f.note" type="text" maxlength="300" :placeholder="t('attention.oneLine')" /></label>
            <label class="fld">
              {{ t('attention.whenInsteadLabel') }}
              <select v-model="f.when" class="w-when">
                <option v-for="p in m.fit?.placement.slice(-1) ?? []" :key="p.end" :value="p.end">{{ when(m.fit!.placement[0]!.start) }}</option>
                <option value="custom">{{ t('move.pickTime') }}</option>
              </select>
            </label>
            <label v-if="f.when === 'custom'" class="fld">{{ t('move.pickTime') }}<input v-model="f.custom" type="datetime-local" class="w-when" /></label>
            <button class="btn pri" type="button" :disabled="busy === `m:${m.commitmentId}` || (pastWindow(m) && !f.note.trim())" @click="reschedule(m)">{{ t('attention.save') }}</button>
          </div>
          <div v-if="pastWindow(m)" class="s">{{ t('attention.pastWindowNote') }}</div>
          <span v-if="messages[`m:${m.commitmentId}`]" class="error s" role="alert">{{ messages[`m:${m.commitmentId}`] }}</span>
        </article>
      </template>

      <template v-if="list.team.length">
        <p class="sec">{{ t('attention.team') }}</p>
        <article v-for="e in list.team" :key="e.planEventId" class="card item-card">
          <div class="line">
            <span class="chip warn">{{ t(e.kind === 'missed' ? 'attention.teamMissed' : 'attention.pastWindow') }}</span>
            <span class="chip">{{ e.person }}</span>
            <span class="s">{{ when(e.at) }}</span>
          </div>
          <div class="t big-t">{{ e.taskTitle }}</div>
          <div class="s">
            {{ [e.reasonCode && e.reasonCode !== 'other' ? t(`task.reasons.${e.reasonCode}`) : null, e.reason].filter(Boolean).join(': ') }}
            <template v-if="e.after[0]"> · {{ t('attention.newTime', { when: when(e.after[0].start) }) }}</template>
          </div>
          <div class="line"><button class="btn" type="button" :disabled="busy === `t:${e.planEventId}`" @click="run(`t:${e.planEventId}`, () => memberApi.dismiss({ planEventId: e.planEventId }))">{{ t('attention.seen') }}</button></div>
        </article>
      </template>

      <template v-if="list.handledToday.length">
        <p class="sec">{{ t('attention.handledToday') }}</p>
        <div class="s">
          {{ t('attention.handledCount', { n: list.handledToday.length }, list.handledToday.length) }} ·
          <button class="link" type="button" :aria-expanded="showHandled" @click="showHandled = !showHandled">{{ showHandled ? t('attention.hide') : t('attention.show') }}</button>
        </div>
        <ul v-if="showHandled" class="handled">
          <li v-for="h in list.handledToday" :key="`${h.taskId}${h.at}`" class="s">{{ time(h.at) }} · {{ h.title }} · {{ t(`attention.handled.${h.kind}`, h.kind) }}</li>
        </ul>
      </template>
    </template>
  </div>
</template>

<style scoped>
.wrap { max-inline-size: 860px; }
.top { margin-block-end: 24px; }
.sec { font-size: 13px; font-weight: 600; color: var(--accent-ink); margin: 28px 0 10px; text-transform: uppercase; letter-spacing: 0.04em; }
.sec.first { margin-block-start: 0; }
.item-card { padding: 20px; display: flex; flex-direction: column; gap: 12px; }
.item-card + .item-card { margin-block-start: 12px; }
.item-card.urgent { border-color: var(--shoulder-line); border-inline-start: 3px solid var(--risk); }
.item-card .s { font-size: 13px; }
.big-t { font-size: 16px; }
.line { display: flex; flex-wrap: wrap; gap: 8px; align-items: center; }
.line.bottom { align-items: flex-end; }
.fld { display: flex; flex-direction: column; gap: 4px; font-size: 12px; font-weight: 500; color: var(--ink-2); }
.fld.grow { flex: 1 1 260px; }
.fld input, .fld select { block-size: 36px; border: 1px solid var(--line-2); border-radius: var(--radius-sm); padding-inline: 10px; font: inherit; font-size: 14px; color: var(--ink); background: var(--surface); box-sizing: border-box; }
.w-est { inline-size: 100px; }
.w-when { inline-size: 200px; }
.handled { margin: 8px 0 0; padding-inline-start: 18px; }
</style>
