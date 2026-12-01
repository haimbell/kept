<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { ApiError } from '../../api/http'
import { memberApi, type HistoryEntry, type SourceContent, type TaskPanel } from '../../api/member'
import { formatEffort } from '../../lib/effort'
import { formatSlot } from '../../lib/moveSlots'
import { speak } from '../../lib/readAloud'
import { formatMinutes, formatTime, todayIn } from '../../lib/time'
import Icon from '../Icon.vue'
import SourceChip from '../SourceChip.vue'
import SampleLinkChip from '../sample/SampleLinkChip.vue'
import { isSampleUrl } from '../../lib/sample'
import TaskDetailSections from './TaskDetailSections.vue'

/**
 * The block panel (design: Block): what the task is, where it came from, why it sits here and what happened to it,
 * with Start, Done, Move, Not relevant (work from your tools: just this one, or things like it too) and Open source. The recap is built only on request, and only offered when an AI
 * provider is set up (the AI slice owns building it).
 */
const props = defineProps<{ taskId: string; timeZone: string; now: string | null }>()
const emit = defineEmits<{ close: []; changed: []; move: [panel: TaskPanel] }>()
const { t, locale } = useI18n()

const panel = ref<TaskPanel | null>(null)
const failed = ref(false)
const busy = ref(false)
const error = ref<string | null>(null)

async function load() {
  try {
    panel.value = await memberApi.panel(props.taskId)
    failed.value = false
  } catch {
    failed.value = true
  }
  if (panel.value?.id === props.taskId) void loadDetails(props.taskId)
  // Someone gave it to you and you haven't replied: opening it counts as seen (a signal for your manager, nothing more).
  const p = panel.value
  if (p?.id === props.taskId && p.waiting) {
    void memberApi.seen(p.id, new URLSearchParams(window.location.search).get('from') === 'push' ? 'push' : 'app').catch(() => undefined)
  }
}

// What the sources say: read live for the owner on open (the server caches it briefly and keeps none of it).
const details = ref<SourceContent[] | null>(null)
const detailsLoading = ref(false)
async function loadDetails(id: string) {
  if (!panel.value?.mine || !panel.value.detailsAvailable) {
    details.value = null
    return
  }
  detailsLoading.value = true
  try {
    const read = await memberApi.details(id)
    if (id === props.taskId) details.value = read.sources
  } catch {
    if (id === props.taskId) details.value = null
  } finally {
    detailsLoading.value = false
  }
}
watch(() => props.taskId, () => (details.value = null))
watch(() => props.taskId, load, { immediate: true })

// Waiting for your reply: its time is only held. Reply opens the Needs attention form for it (Accept, Pick a time, Can't by then).
const route = useRoute()
const router = useRouter()
const givenBy = computed(() => panel.value?.sources.find((s) => s.kind === 'person')?.label ?? null)
const reply = () => void router.replace({ query: { ...route.query, attention: `a:${props.taskId}` } })
defineExpose({ reload: load })

const time = (i: string) => formatTime(i, props.timeZone, locale.value)
const today = computed(() => todayIn(props.timeZone))
function when(instant: string) {
  return todayIn(props.timeZone, new Date(instant)) === today.value ? t('task.todayAt', { time: time(instant) }) : formatSlot(instant, props.timeZone, locale.value)
}
const fmtMinutes = (m: number) => formatMinutes(m, locale.value)

async function act(action: () => Promise<unknown>) {
  busy.value = true
  error.value = null
  try {
    await action()
    await load()
    emit('changed')
  } catch (e) {
    error.value = e instanceof ApiError && e.status === 409 ? t('task.conflict') : t('task.failedAction')
  } finally {
    busy.value = false
  }
}

const start = () => act(() => memberApi.start(props.taskId))
const done = () => act(() => memberApi.done(props.taskId))

// Not relevant: drop it, and with "things like this" Kept ignores similar items from now on.
const dismissing = ref(false)
const notice = ref<string | null>(null)
watch(() => props.taskId, () => {
  dismissing.value = false
  notice.value = null
})
const notRelevant = (similar: boolean) =>
  act(async () => {
    const result = await memberApi.notRelevant(props.taskId, similar)
    dismissing.value = false
    notice.value = t(result.rule ? 'task.dismiss.droppedRule' : 'task.dismiss.dropped')
  })

const openSource = computed(() => panel.value?.sources.find((s) => s.url))
const sourceButton = computed(() => (openSource.value?.kind === 'email' ? t('task.openThread') : t('task.openSource')))

const triggerChip = computed(() => {
  const p = panel.value
  if (!p?.trigger) return null
  const kind = p.trigger.source === 'webhook' ? t('task.trigger.webhook') : p.trigger.source === 'slack' ? t('task.trigger.slack') : t('task.trigger.email')
  return p.trigger.clientTier ? `${kind} · ${p.trigger.clientTier}` : kind
})

const subline = computed(() => {
  const p = panel.value
  if (!p?.trigger) return null
  return [p.trigger.summary, t('task.received', { when: when(p.trigger.occurredAt) })].filter(Boolean).join(' · ')
})

const due = computed(() => {
  const p = panel.value
  if (!p) return null
  const at = p.deadlineAt ?? p.targetAt
  if (!at) return null
  const whose = p.commitment ? t('task.yourCommitment') : p.policy ? t('task.companyWindow') : null
  return [when(at), whose].filter(Boolean).join(' · ')
})

const effort = computed(() => {
  const p = panel.value
  if (!p) return ''
  const parts: string[] = []
  if (p.effortSeconds) parts.push(t('task.effortYours', { effort: formatEffort(p.effortSeconds, locale.value) }))
  if (p.managerEffortSeconds) parts.push(t('task.effortManager', { effort: formatEffort(p.managerEffortSeconds, locale.value) }))
  if (p.hintEffortSeconds) parts.push(t('task.effortHint', { effort: formatEffort(p.hintEffortSeconds, locale.value) }))
  return parts.length ? parts.join(' · ') : t('task.effortDefault', { effort: formatEffort(p.effectiveEffortSeconds, locale.value) })
})

const policy = computed(() => {
  const p = panel.value?.policy
  return p ? t('task.policyLine', { name: p.name, target: fmtMinutes(p.targetMinutes), deadline: fmtMinutes(p.deadlineMinutes) }) : null
})

const why = computed(() => {
  const p = panel.value
  if (!p?.why) return null
  const w = p.why
  const lines: string[] = []
  if (w.rule === 'pinned') lines.push(t('task.why.pinned'))
  else if (w.rule === 'notBefore' && p.planned[0]) lines.push(t('task.why.notBefore', { when: when(p.planned[0].start) }))
  else if (w.rule === 'deadline') lines.push(t(p.targetAt ? 'task.why.beforeTarget' : 'task.why.beforeDeadline', { minutes: fmtMinutes(p.minBlockMinutes) }))
  else lines.push(t('task.why.rank', { rank: p.rank }))
  if (w.causeTitle && w.lastKind && w.lastKind !== 'scheduled') lines.push(t('task.why.because', { title: w.causeTitle }))
  for (const pushed of w.pushed.slice(0, 3)) {
    lines.push(pushed.after[0] ? t('task.why.pushed', { title: pushed.title, when: when(pushed.after[0].start) }) : t('task.why.pushedOut', { title: pushed.title }))
  }
  return lines.join(' ')
})

function historyText(h: HistoryEntry): string {
  const at = h.after[0]?.start
  const reason = h.reasonCode ? t(`task.reasons.${h.reasonCode}`) : null
  const said = [reason, h.reason].filter(Boolean).join(': ')
  const who = h.byMe ? t('task.history.you') : (h.actor ?? t('task.history.kept'))
  let text: string
  switch (h.kind) {
    case 'scheduled': text = at ? t('task.history.scheduled', { when: when(at) }) : t('task.history.scheduledNoTime'); break
    case 'moved': text = at ? t(h.actor ? 'task.history.movedBy' : 'task.history.moved', { who, when: when(at) }) : t('task.history.movedNoTime'); break
    case 'movedPastWindow': text = t('task.history.movedPastWindow', { who, when: at ? when(at) : '' }); break
    case 'split': text = h.causeTitle ? t('task.history.splitAround', { title: h.causeTitle }) : t('task.history.split'); break
    case 'missed': text = at ? t('task.history.missedNewTime', { when: when(at) }) : t('task.history.missed'); break
    case 'committed': text = at ? t('task.history.committed', { who, when: when(at) }) : t('task.history.committedNoTime', { who }); break
    case 'updated': case 'reprioritised': text = t('task.history.updated', { who, fields: h.changed.map((c) => t(`task.fields.${c}`, c)).join(', ') }); break
    case 'created': case 'claimed': case 'declined': case 'cantByThen': case 'started':
      text = t(`task.history.${h.kind}`, { who }); break
    default: text = t(`task.history.${h.kind}`)
  }
  if (h.kind === 'moved' && h.causeTitle && !h.actor) text += ` ${t('task.history.forTitle', { title: h.causeTitle })}`
  return said ? `${text} · ${said}` : text
}

const historyLines = computed(() => {
  const p = panel.value
  if (!p) return []
  const lines = p.history.map((h) => ({ at: h.at, text: historyText(h) }))
  if (p.trigger) {
    const what = p.trigger.source === 'webhook' ? t('task.history.signupDetected') : p.trigger.source === 'slack' ? t('task.history.slackDetected') : t('task.history.emailDetected')
    lines.unshift({ at: p.trigger.detectedAt, text: p.trigger.summary ? `${what} (${p.trigger.summary})` : what })
  }
  return lines.slice(-12)
})

// Tags: chips you can remove, plus "+ tag".
const adding = ref(false)
const newTag = ref('')
async function saveTags(tags: string[]) {
  await act(() => memberApi.setTags(props.taskId, tags))
}
async function addTag() {
  const tag = newTag.value.trim()
  adding.value = false
  newTag.value = ''
  if (tag && panel.value && !panel.value.tags.includes(tag)) await saveTags([...panel.value.tags, tag])
}

// Recap: manual, on request. Not kept: it lives only in this panel while it's open.
const recap = ref<Awaited<ReturnType<typeof memberApi.recap>> | null>(null)
const recapFailed = ref(false)
const recapBusy = ref(false)
async function buildRecap() {
  recapBusy.value = true
  recapFailed.value = false
  try {
    recap.value = await memberApi.recap(props.taskId)
  } catch {
    recapFailed.value = true
  } finally {
    recapBusy.value = false
  }
}
watch(() => props.taskId, () => (recap.value = null))
function readRecap() {
  if (recap.value) speak(recap.value.points.map((p) => p.text).join(' '), locale.value)
}
</script>

<template>
  <aside class="card panel" :aria-label="t('task.label')">
    <p v-if="failed" class="error" role="alert">{{ t('task.failed') }} <button class="link" type="button" @click="load">{{ t('common.retry') }}</button></p>
    <p v-else-if="!panel" class="muted">{{ t('common.loading') }}</p>
    <template v-else>
      <div class="head">
        <div class="grow">
          <div class="chips">
            <span v-if="panel.timeClass === 'deadlineBound'" class="chip due">{{ t('calendar.deadline') }}</span>
            <span v-if="triggerChip" class="chip">{{ triggerChip }}</span>
            <span v-if="panel.status !== 'open'" class="chip">{{ t(`task.status.${panel.status}`) }}</span>
          </div>
          <h2 class="title">{{ panel.title }}</h2>
          <div v-if="subline" class="s">{{ subline }}</div>
        </div>
        <button class="btn sm" type="button" :aria-label="t('task.close')" @click="emit('close')">✕</button>
      </div>

      <div v-if="panel.waiting" class="waiting" role="note">
        <span class="chip waiting">{{ t('calendar.waitingForYou') }}</span>
        <span class="s">{{ givenBy ? t('task.waiting.line', { name: givenBy }) : t('task.waiting.lineNoFrom') }}</span>
        <button class="btn sm pri" type="button" @click="reply">{{ t('task.waiting.reply') }}</button>
      </div>

      <div v-if="panel.status === 'open'" class="chips actions">
        <button v-if="panel.mine && !panel.startedAt" class="btn sm pri" type="button" :disabled="busy" @click="start">{{ t('task.start') }}</button>
        <span v-else-if="panel.startedAt" class="chip due">{{ t('task.startedAt', { time: time(panel.startedAt) }) }}</span>
        <button v-if="panel.canEdit" class="btn sm" :class="{ pri: !panel.mine || !!panel.startedAt }" type="button" :disabled="busy" @click="done">{{ t('today.done') }}</button>
        <button v-if="panel.mine" class="btn sm" type="button" :disabled="busy" @click="emit('move', panel)">{{ t('task.move') }}</button>
        <button v-if="panel.canDismiss" class="btn sm" type="button" :disabled="busy" :aria-expanded="dismissing" @click="dismissing = !dismissing">{{ t('task.dismiss.button') }}</button>
        <SampleLinkChip v-if="openSource && isSampleUrl(openSource.url)" />
        <a v-else-if="openSource" class="btn sm" :href="openSource.url!" target="_blank" rel="noopener noreferrer">{{ sourceButton }} ↗</a>
      </div>
      <div v-if="dismissing && panel.canDismiss && panel.status === 'open'" class="dismiss" role="group" :aria-label="t('task.dismiss.button')">
        <span class="s">{{ t('task.dismiss.ask') }}</span>
        <div class="chips">
          <button class="btn sm" type="button" :disabled="busy" @click="notRelevant(false)">{{ t('task.dismiss.one') }}</button>
          <button class="btn sm" type="button" :disabled="busy" @click="notRelevant(true)">{{ t('task.dismiss.similar') }}</button>
          <button class="link cancel" type="button" @click="dismissing = false">{{ t('task.dismiss.cancel') }}</button>
        </div>
        <span class="s muted">{{ t('task.dismiss.hint') }}</span>
      </div>
      <p v-if="notice" class="s" role="status">{{ notice }}</p>
      <p v-if="error" class="error s" role="alert">{{ error }}</p>
      <!-- The page puts the block's time fields here (today/TimeEdit) when a block on the calendar opened the panel. -->
      <slot name="schedule" />

      <TaskDetailSections :panel="panel" :sources="details" :loading="detailsLoading" :time-zone="timeZone" />

      <div class="kvs">
        <div v-if="panel.sources.length" class="kv"><span class="muted">{{ t('task.source') }}</span><span class="chips end"><SourceChip v-for="(src, i) in panel.sources" :key="i" :source="src" /></span></div>
        <div class="kv">
          <span class="muted">{{ t('task.tags') }}</span>
          <span class="chips end">
            <span v-for="tag in panel.tags" :key="tag" class="tg">
              {{ tag }}<button v-if="panel.canEdit" class="x" type="button" :aria-label="t('task.removeTag', { tag })" @click="saveTags(panel.tags.filter((x) => x !== tag))">×</button>
            </span>
            <template v-if="panel.canEdit">
              <input v-if="adding" v-model="newTag" class="tag-input" maxlength="40" :aria-label="t('task.newTag')" @keydown.enter.prevent="addTag" @keydown.esc="adding = false" @blur="addTag" />
              <button v-else class="tg add" type="button" @click="adding = true">{{ t('task.addTag') }}</button>
            </template>
          </span>
        </div>
        <div v-if="policy" class="kv"><span class="muted">{{ t('task.policy') }}</span><span>{{ policy }}</span></div>
        <div v-if="due" class="kv"><span class="muted">{{ t('task.due') }}</span><span>{{ due }}</span></div>
        <div class="kv"><span class="muted">{{ t('task.effort') }}</span><span>{{ effort }}</span></div>
        <div class="kv"><span class="muted">{{ t('task.minBlock') }}</span><span>{{ fmtMinutes(panel.minBlockMinutes) }}</span></div>
        <div v-if="panel.context" class="kv"><span class="muted">{{ t('task.context') }}</span><span>{{ panel.context }}</span></div>
        <div v-if="why" class="kv"><span class="muted">{{ t('task.whyHere') }}</span><span>{{ why }}</span></div>
      </div>

      <section v-if="panel.recapAvailable" class="recap" :aria-label="t('task.recap')">
        <div class="recap-head">
          <p class="ch">{{ t('task.recap') }}</p>
          <span v-if="recap" class="s">{{ t('task.recapBuilt', { time: time(recap.builtAt), count: recap.sources.length }) }}</span>
          <span class="spacer"></span>
          <button class="btn sm" type="button" :disabled="recapBusy" @click="buildRecap">{{ recap ? t('task.rebuild') : t('task.buildRecap') }}</button>
          <button v-if="recap" class="btn sm" type="button" :aria-label="t('task.readRecap')" @click="readRecap"><Icon name="speaker" /></button>
        </div>
        <p v-if="recapFailed" class="error s" role="alert">{{ t('task.recapFailed') }}</p>
        <ul v-if="recap" class="rc">
          <li v-for="(point, i) in recap.points" :key="i">
            <b v-if="point.kind">{{ t(`task.recapKind.${point.kind}`) }}</b> {{ point.text }}
          </li>
        </ul>
        <div v-if="recap?.sources.length" class="src">
          <template v-for="(s, i) in recap.sources" :key="i">
            <SampleLinkChip v-if="isSampleUrl(s.url)" :label="s.label" />
            <a v-else :href="s.url ?? undefined" target="_blank" rel="noopener noreferrer">{{ s.label }}</a>
          </template>
        </div>
        <p v-if="!recap" class="s">{{ t('task.recapHint') }}</p>
      </section>

      <section v-if="historyLines.length">
        <p class="ch">{{ t('task.history.title') }}</p>
        <div class="hist">
          <span v-for="(h, i) in historyLines" :key="i">{{ when(h.at) }} · {{ h.text }}</span>
        </div>
      </section>
    </template>
  </aside>
</template>

<style scoped>
.waiting { display: flex; flex-wrap: wrap; align-items: center; gap: 8px 10px; padding: 10px 12px; margin-block-end: 12px; border-radius: var(--radius-sm); border: 1.5px dashed var(--accent-mid); background: var(--accent-soft); }
.waiting .s { flex: 1 1 200px; color: var(--accent-ink); }
.panel { flex: 2 1 380px; min-inline-size: 0; padding: 20px; display: flex; flex-direction: column; gap: 18px; box-sizing: border-box; }
.head { display: flex; align-items: flex-start; gap: 12px; }
.grow { flex: 1 1 0; display: flex; flex-direction: column; gap: 8px; min-inline-size: 0; }
.title { margin: 0; font-size: 20px; letter-spacing: -0.01em; }
.actions { gap: 8px; }
.dismiss { display: flex; flex-direction: column; gap: 8px; padding: 10px 12px; border-radius: var(--radius-sm); border: 1px solid var(--line); background: var(--line-soft); }
.dismiss .cancel { margin: 0; }
.kvs .kv { border-block-start: 1px solid var(--line-soft); }
.kvs .kv > span:last-child { text-align: end; }
.chips.end { justify-content: flex-end; }
.kvs .tg, .kvs :deep(.sr) { block-size: 22px; padding-inline: 7px; font-size: 12px; }
.tg .x { border: 0; background: none; padding: 0; margin-inline-start: 4px; color: var(--faint); cursor: pointer; font: inherit; }
.tg.add { border: 1px dashed var(--line-2); background: var(--surface); cursor: pointer; font: inherit; font-size: 12px; }
.tag-input { block-size: 22px; inline-size: 110px; border: 1px solid var(--line-2); border-radius: 4px; padding-inline: 6px; font: inherit; font-size: 12px; }
.recap { border: 1px solid var(--line); border-radius: 10px; padding: 14px; background: #fafafa; display: flex; flex-direction: column; gap: 10px; }
.recap-head { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
.recap-head .ch { margin: 0; }
.rc { margin: 0; padding-inline-start: 18px; display: flex; flex-direction: column; gap: 8px; font-size: 13px; }
.src { display: flex; flex-wrap: wrap; gap: 8px; font-size: 12px; }
.src a { display: inline-flex; align-items: center; block-size: 24px; padding-inline: 8px; border: 1px solid var(--line); border-radius: 6px; text-decoration: none; color: var(--ink-2); }
.hist { display: flex; flex-direction: column; gap: 6px; font-size: 12px; color: var(--muted); }
section .ch { margin-block-end: 8px; }
</style>
