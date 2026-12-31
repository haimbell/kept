<script setup lang="ts">
import { shownTitle } from '../../lib/privateTitle'
import { computed, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { memberApi, type AttentionList } from '../../api/member'
import type { Attention } from '../../composables/useAttention'
import { routinesApi } from '../../api/routines'
import { formatEffort } from '../../lib/effort'
import DoesntFitCard from './DoesntFitCard.vue'
import { cadenceLine, dueDate, leadLine } from '../../lib/routines'

/**
 * The Needs attention forms (design: Attention), shown in Today's "need you" drawer: claim or pass on a mission, reply to
 * a task someone gave you (accept it with your estimate at Kept's time, pick a time, or say you can't by then and
 * why: any reply clears it), accept a manager's routine once (or decline it), say what happened to a missed commitment and
 * when instead, choose what happens with work you gave that doesn't fit in time, and mark a team move seen. With `only` (an item key such as a:task-id) just that item; without it
 * everything, plus what was handled today.
 */
const props = defineProps<{ a: Attention; only?: string | null }>()
const { t, locale } = useI18n()
const showHandled = ref(false)

const list = computed(() => props.a.list.value)
const failed = computed(() => props.a.failed.value)
const count = computed(() => props.a.count.value)
const keep = (key: string) => !props.only || props.only === key
const unassigned = computed(() => (list.value?.unassigned ?? []).filter((u) => keep(`u:${u.task.id}`)))
const toAccept = computed(() => (list.value?.toAccept ?? []).filter((x) => keep(`a:${x.task.id}`)))
const routines = computed(() => (list.value?.routines ?? []).filter((r) => keep(`r:${r.id}`)))
const missedItems = computed(() => (list.value?.missed ?? []).filter((m) => keep(`m:${m.commitmentId}`)))
const doesntFit = computed(() => (list.value?.doesntFit ?? []).filter((f) => keep(`f:${f.taskId}`)))
const team = computed(() => (list.value?.team ?? []).filter((e) => keep(`t:${e.planEventId}`)))

/** The time Accept takes: what Kept holds for it in your plan, else where the dry run would put it. */
const slotOf = (x: AttentionList['toAccept'][number]) => {
  if (x.held?.length) return { start: x.held[0]!.start, end: x.held.at(-1)!.end }
  const p = x.fit?.placement
  return p?.length ? { start: p[0]!.start, end: p.at(-1)!.end } : null
}

/** "By then": the task's target, else its deadline. */
const dueOf = (x: { task: { targetAt: string | null; deadlineAt: string | null } }) => x.task.targetAt ?? x.task.deadlineAt

// "Pick a time" on a push opens straight on the time picker.
const route = useRoute()
watch([toAccept, () => route.query.pick], ([items, pick]) => {
  if (pick !== '1') return
  for (const x of items) {
    const f = props.a.accept[x.task.id]
    if (f) f.proposing = true
  }
}, { immediate: true })
</script>

<template>
  <div class="forms">
    <p v-if="failed" class="card error" role="alert">{{ t('attention.loadFailed') }} <button class="link" type="button" @click="a.load">{{ t('common.retry') }}</button></p>
    <p v-else-if="!list" class="muted">{{ t('common.loading') }}</p>
    <template v-else>
      <p v-if="!only && count === 0" class="card empty">{{ t('attention.nothing') }}</p>

      <template v-if="unassigned.length">
        <p class="sec">{{ t('attention.unassigned') }}</p>
        <article v-for="u in unassigned" :key="u.task.id" class="card item-card" :class="{ urgent: (a.minutesTo(u.task.targetAt) ?? 1e9) < 120 }">
          <div class="line">
            <span class="chip warn">{{ t('attention.unassignedMission') }}</span>
            <span v-if="a.minutesTo(u.task.targetAt ?? u.task.deadlineAt) !== null" class="chip warn">
              {{ a.minutesTo(u.task.targetAt ?? u.task.deadlineAt)! > 0 ? t('attention.toTarget', { duration: a.fmt(a.minutesTo(u.task.targetAt ?? u.task.deadlineAt)!) }) : t('attention.overdue') }}
            </span>
            <span v-if="a.policyLine(u.task)" class="s">{{ a.policyLine(u.task) }}</span>
          </div>
          <div class="t big-t">{{ u.task.title }}</div>
          <div v-if="u.task.trigger?.summary" class="s quote">{{ u.task.trigger.summary }}</div>
          <div v-if="a.fitLine(u.fit, a.windowPassed(u.task))" class="s">{{ a.fitLine(u.fit, a.windowPassed(u.task)) }}</div>
          <div class="line">
            <button class="btn pri" type="button" :disabled="a.busy.value === `u:${u.task.id}` || (u.fit !== null && !u.fit.fits)" @click="a.claim(u.task.id)">
              {{ u.fit?.fits && u.fit.placement[0] ? t('attention.takeAt', { time: a.when(u.fit.placement[0].start) }) : t('attention.take') }}
            </button>
            <button class="btn" type="button" :disabled="a.busy.value === `u:${u.task.id}`" @click="a.run(`u:${u.task.id}`, () => memberApi.dismiss({ workItemId: u.task.id }))">{{ t('attention.notMe') }}</button>
            <a v-if="u.task.trigger?.url" class="btn" :href="u.task.trigger.url" target="_blank" rel="noopener noreferrer">{{ t(u.task.trigger.source === 'webhook' ? 'task.openSource' : 'task.openThread') }} ↗</a>
            <span v-if="a.messages[`u:${u.task.id}`]" class="error s" role="alert">{{ a.messages[`u:${u.task.id}`] }}</span>
          </div>
        </article>
      </template>

      <template v-if="toAccept.length || routines.length">
        <p class="sec">{{ t('attention.toAccept') }}</p>
        <article v-for="x in toAccept" :key="x.task.id" class="card item-card">
          <div class="line">
            <span v-if="x.from" class="chip">{{ t('calendar.source.person', { name: x.from }) }}</span>
            <span v-else-if="x.source" class="chip">{{ x.source }}</span>
            <span class="chip">{{ t(`add.horizons.${x.task.horizon}`) }} · {{ t('calendar.rank', { rank: x.task.rank }) }}</span>
            <span v-if="dueOf(x)" class="chip due">{{ t('attention.dueBy', { when: a.when(dueOf(x)!) }) }}</span>
          </div>
          <div class="t big-t">{{ x.task.title }}</div>
          <div class="s">
            {{ x.task.managerEffortSeconds && x.from ? t('attention.theirEstimate', { name: x.from, effort: formatEffort(x.task.managerEffortSeconds, locale) }) : '' }}
            {{ x.held?.length ? t('attention.heldFor', { when: a.when(x.held[0]!.start) }) : a.fitLine(x.fit) }}
          </div>
          <div v-for="f in [a.accept[x.task.id]!]" :key="x.task.id" class="reply">
            <div v-if="f.drop" class="line bottom">
              <span class="s">{{ t('task.dismiss.ask') }}</span>
              <button class="btn" type="button" :disabled="a.busy.value === `a:${x.task.id}`" @click="a.notRelevant(x.task.id, false)">{{ t('task.dismiss.one') }}</button>
              <button class="btn" type="button" :disabled="a.busy.value === `a:${x.task.id}`" @click="a.notRelevant(x.task.id, true)">{{ t('task.dismiss.similar') }}</button>
              <button class="btn" type="button" @click="f.drop = false">{{ t('attention.cancel') }}</button>
            </div>
            <div v-else-if="!f.cant" class="line bottom">
              <label class="fld">{{ t('attention.yourEstimate') }}<input v-model="f.estimate" type="text" class="w-est" /></label>
              <label v-if="!f.proposing" class="fld">
                {{ t('attention.when') }}
                <select v-model="f.when" class="w-when"><option v-if="slotOf(x)" :value="slotOf(x)!.end">{{ a.when(slotOf(x)!.start) }}</option></select>
              </label>
              <label v-else class="fld">{{ t('attention.startAt') }}<input v-model="f.custom" type="datetime-local" class="w-when" /></label>
              <button class="btn pri" type="button" :disabled="a.busy.value === `a:${x.task.id}`" @click="a.commit(x.task.id)">{{ t('attention.accept') }}</button>
              <button v-if="!f.proposing" class="btn" type="button" @click="f.proposing = true">{{ t('attention.pickTime') }}</button>
              <button v-if="x.source && !x.from" class="btn" type="button" @click="f.drop = true">{{ t('task.dismiss.button') }}</button>
              <button v-else class="btn" type="button" @click="f.cant = true">{{ t('attention.cantByThen') }}</button>
            </div>
            <form v-else class="line bottom" @submit.prevent="a.cantByThen(x.task.id)">
              <label class="fld grow">
                {{ dueOf(x) ? t('attention.cantWhyBy', { when: a.when(dueOf(x)!) }) : t('attention.cantWhy') }}
                <input v-model="f.reason" type="text" maxlength="300" required :placeholder="t('attention.oneLine')" />
              </label>
              <button class="btn pri" type="submit" :disabled="a.busy.value === `a:${x.task.id}` || !f.reason.trim()">{{ t('attention.send') }}</button>
              <button class="btn" type="button" @click="f.cant = false">{{ t('attention.cancel') }}</button>
            </form>
            <div v-if="f.cant" class="s">{{ x.from ? t('attention.cantNote', { name: x.from }) : t('attention.cantNoteNoFrom') }}</div>
          </div>
          <span v-if="a.messages[`a:${x.task.id}`]" class="error s" role="alert">{{ a.messages[`a:${x.task.id}`] }}</span>
        </article>
        <article v-for="r in routines" :key="r.id" class="card item-card">
          <div class="line">
            <span v-if="r.from" class="chip">{{ t('calendar.source.person', { name: r.from }) }}</span>
            <span class="chip">{{ t('routines.accept.chip') }}</span>
          </div>
          <div class="t big-t">{{ r.title }}</div>
          <div class="s">
            {{ t('routines.accept.line', { cadence: cadenceLine(r, t, locale), lead: leadLine(r.leadDays, t) }) }}
            {{ r.from ? t('routines.accept.theirEstimate', { name: r.from, effort: formatEffort(r.effortMinutes * 60, locale) }) : t('routines.each', { effort: formatEffort(r.effortMinutes * 60, locale) }) }}
            <template v-if="r.nextDue">{{ t('routines.accept.first', { date: dueDate(r.nextDue, locale) }) }}</template>
          </div>
          <div v-if="r.notes" class="s">{{ r.notes }}</div>
          <div v-for="f in [a.routineAccept[r.id]!]" :key="r.id" class="line bottom">
            <label class="fld">{{ t('attention.yourEstimate') }}<input v-model="f.estimate" type="text" class="w-est" /></label>
            <button class="btn pri" type="button" :disabled="a.busy.value === `r:${r.id}`" @click="a.acceptRoutine(r.id)">{{ t('routines.accept.button') }}</button>
            <button class="btn" type="button" :disabled="a.busy.value === `r:${r.id}`" @click="a.run(`r:${r.id}`, () => routinesApi.decline(r.id))">{{ t('routines.accept.decline') }}</button>
          </div>
          <span v-if="a.messages[`r:${r.id}`]" class="error s" role="alert">{{ a.messages[`r:${r.id}`] }}</span>
        </article>
      </template>

      <template v-if="missedItems.length">
        <p class="sec">{{ t('attention.missed') }}</p>
        <article v-for="m in missedItems" :key="m.commitmentId" class="card item-card">
          <div class="line">
            <span class="chip warn">{{ t('attention.missed') }}</span>
            <span class="s">{{ [t('attention.wasDue', { when: a.when(m.dueAt) }), m.placed?.[0] ? t('today.needs.movedTo', { when: a.when(m.placed[0].start) }) : null, m.task.policy?.name].filter(Boolean).join(' · ') }}</span>
          </div>
          <div class="t big-t">{{ m.task.title }}</div>
          <div v-for="f in [a.missed[m.commitmentId]!]" :key="m.commitmentId" class="line bottom">
            <label class="fld grow">{{ t('attention.whatHappened') }}<input v-model="f.note" type="text" maxlength="300" :placeholder="t('attention.oneLine')" /></label>
            <label class="fld">
              {{ t('attention.whenInsteadLabel') }}
              <select v-model="f.when" class="w-when">
                <option v-for="p in m.placed?.slice(-1) ?? []" :key="p.end" :value="p.end">{{ a.when(m.placed![0]!.start) }}</option>
                <option v-for="p in m.fit?.placement.slice(-1) ?? []" :key="p.end" :value="p.end">{{ a.when(m.fit!.placement[0]!.start) }}</option>
                <option value="custom">{{ t('move.pickTime') }}</option>
              </select>
            </label>
            <label v-if="f.when === 'custom'" class="fld">{{ t('move.pickTime') }}<input v-model="f.custom" type="datetime-local" class="w-when" /></label>
            <button class="btn pri" type="button" :disabled="a.busy.value === `m:${m.commitmentId}` || (a.pastWindow(m) && !f.note.trim())" @click="a.reschedule(m)">{{ t('attention.save') }}</button>
          </div>
          <div v-if="a.pastWindow(m)" class="s">{{ t('attention.pastWindowNote') }}</div>
          <span v-if="a.messages[`m:${m.commitmentId}`]" class="error s" role="alert">{{ a.messages[`m:${m.commitmentId}`] }}</span>
        </article>
      </template>

      <template v-if="doesntFit.length">
        <p class="sec">{{ t('attention.doesntFit.section') }}</p>
        <article v-for="f in doesntFit" :key="f.taskId" class="card item-card"><DoesntFitCard :item="f" @changed="a.refresh" /></article>
      </template>

      <template v-if="team.length">
        <p class="sec">{{ t('attention.team') }}</p>
        <article v-for="e in team" :key="e.planEventId" class="card item-card">
          <div class="line">
            <span class="chip warn">{{ t(e.kind === 'missed' ? 'attention.teamMissed' : e.kind === 'cantByThen' ? 'attention.teamCantByThen' : 'attention.pastWindow') }}</span>
            <span class="chip">{{ e.person }}</span>
            <span class="s">{{ a.when(e.at) }}</span>
          </div>
          <div class="t big-t">{{ shownTitle(e.taskTitle, t) }}</div>
          <div class="s">
            {{ [e.reasonCode && e.reasonCode !== 'other' ? t(`task.reasons.${e.reasonCode}`) : null, e.reason].filter(Boolean).join(': ') }}
            <template v-if="e.after[0]"> · {{ t('attention.newTime', { when: a.when(e.after[0].start) }) }}</template>
          </div>
          <div class="line"><button class="btn" type="button" :disabled="a.busy.value === `t:${e.planEventId}`" @click="a.run(`t:${e.planEventId}`, () => memberApi.dismiss({ planEventId: e.planEventId }))">{{ t('attention.seen') }}</button></div>
        </article>
      </template>

      <template v-if="!only && list.handledToday.length">
        <p class="sec">{{ t('attention.handledToday') }}</p>
        <div class="s">
          {{ t('attention.handledCount', { n: list.handledToday.length }, list.handledToday.length) }} ·
          <button class="link" type="button" :aria-expanded="showHandled" @click="showHandled = !showHandled">{{ showHandled ? t('attention.hide') : t('attention.show') }}</button>
        </div>
        <ul v-if="showHandled" class="handled">
          <li v-for="h in list.handledToday" :key="`${h.taskId}${h.at}`" class="s">{{ a.time(h.at) }} · {{ h.title }} · {{ t(`attention.handled.${h.kind}`, h.kind) }}</li>
        </ul>
      </template>
    </template>
  </div>
</template>


<style scoped>
.sec { font-size: 13px; font-weight: 600; color: var(--accent-ink); margin: 28px 0 10px; text-transform: uppercase; letter-spacing: 0.04em; }
.forms > .sec:first-child { margin-block-start: 0; }
.item-card { padding: 20px; display: flex; flex-direction: column; gap: 12px; }
.item-card + .item-card { margin-block-start: 12px; }
.item-card.urgent { border-color: var(--shoulder-line); border-inline-start: 3px solid var(--risk); }
.item-card .s { font-size: 13px; }
.big-t { font-size: 16px; }
.quote { color: var(--ink-2); border-inline-start: 2px solid var(--line-2); padding-inline-start: 10px; display: -webkit-box; -webkit-line-clamp: 2; -webkit-box-orient: vertical; overflow: hidden; }
.line { display: flex; flex-wrap: wrap; gap: 8px; align-items: center; }
.line.bottom { align-items: flex-end; }
.fld { display: flex; flex-direction: column; gap: 4px; font-size: 12px; font-weight: 500; color: var(--ink-2); }
.fld.grow { flex: 1 1 260px; }
.fld input, .fld select { block-size: 36px; border: 1px solid var(--line-2); border-radius: var(--radius-sm); padding-inline: 10px; font: inherit; font-size: 14px; color: var(--ink); background: var(--surface); box-sizing: border-box; }
.w-est { inline-size: 100px; }
.w-when { inline-size: 200px; }
.handled { margin: 8px 0 0; padding-inline-start: 18px; }
.reply { display: flex; flex-direction: column; gap: 8px; }
.reply form { margin: 0; }
</style>
