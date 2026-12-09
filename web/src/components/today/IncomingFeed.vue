<script setup lang="ts">
import { liveMotion, useLiveChanges } from '../../lib/live'
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import type { IncomingItem } from '../../api/incoming'
import { useProviders } from '../../composables/useProviders'
import { feedbackActions, itemTitle, outcomeLine, type FeedbackKind } from '../../lib/incoming'
import { formatTime } from '../../lib/time'
import ProviderChip from '../sources/ProviderChip.vue'

/**
 * Today's Incoming feed: what came in, from which source (chip with its deep link), what intake did and why in one
 * line, and one-tap corrections (Not relevant, Not now, Wrong). Titles and reasons come from outside: rendered as text.
 * The header's #status slot takes the sources' status (SourcesStatus).
 */
const props = withDefaults(defineProps<{ items: IncomingItem[]; timeZone: string; now?: Date; busy?: string | null; effects?: Record<string, string>; limit?: number }>(), {
  now: () => new Date(),
  busy: null,
  effects: () => ({}),
  limit: 5,
})
const emit = defineEmits<{ feedback: [item: IncomingItem, kind: FeedbackKind]; done: [item: IncomingItem]; keepOpen: [item: IncomingItem]; open: [taskId: string] }>()
const { t, locale } = useI18n()
const providers = useProviders()

const all = ref(false)
const shown = computed(() => (all.value ? props.items : props.items.slice(0, props.limit)))
const line = (item: IncomingItem) => {
  const l = outcomeLine(item, props.timeZone, locale.value, props.now, providers.name)
  return t(l.key, l.values)
}
/** What the item says happened changed (planned, done in the source, assigned): a pulse on a live reload. */
const liveChanged = useLiveChanges(() => props.items, (i) => i.id, (i) => `${i.outcome}|${i.work?.status}|${i.suggestDone}|${i.feedback}`)
const canOpen = (item: IncomingItem) => !!item.work && item.work.status === 'open' && !item.assignedElsewhere
</script>

<template>
  <section class="card feed" :aria-label="t('incoming.title')">
    <p class="ch feed-h"><span>{{ t('incoming.title') }}</span><span v-if="items.length" class="count">{{ t('incoming.today', { n: items.length }) }}</span><slot name="status" /></p>
    <p v-if="!items.length" class="s empty-line">{{ t('incoming.empty') }}</p>
    <TransitionGroup name="live" :css="liveMotion">
    <article v-for="item in shown" :key="item.id" class="in" :class="{ 'live-changed': liveChanged.has(item.id) }" :data-outcome="item.outcome">
      <div class="chips in-meta">
        <ProviderChip :chip="{ provider: item.provider, title: item.title, url: item.url }" />
        <span class="s">{{ formatTime(item.receivedAt, timeZone, locale) }}</span>
        <span v-if="item.actorName" class="s actor">· {{ item.actorName }}</span>
      </div>
      <button v-if="canOpen(item)" class="in-title t" type="button" @click="emit('open', item.work!.id)">{{ itemTitle(item) }}</button>
      <span v-else class="in-title t">{{ itemTitle(item) }}</span>
      <div class="s in-what"><span class="outcome">{{ line(item) }}</span><template v-if="item.reason"> · {{ item.reason }}</template></div>

      <div v-if="item.suggestDone" class="done-in">
        <span class="s">{{ t('incoming.doneInSource', { source: providers.name(item.provider) }) }}</span>
        <button class="btn sm pri" type="button" :disabled="busy === item.id" @click="emit('done', item)">{{ t('incoming.markDone') }}</button>
        <button class="btn sm" type="button" :disabled="busy === item.id" @click="emit('keepOpen', item)">{{ t('incoming.keepOpen') }}</button>
      </div>
      <div v-if="feedbackActions(item).length" class="acts" role="group" :aria-label="t('incoming.correct')">
        <button v-for="kind in feedbackActions(item)" :key="kind" class="act" type="button" :disabled="busy === item.id" @click="emit('feedback', item, kind)">
          {{ t(`incoming.actions.${kind}`) }}
        </button>
      </div>
      <p v-if="effects[item.id]" class="s effect" role="status">{{ t(`incoming.effects.${effects[item.id]}`) }}</p>
      <p v-else-if="item.feedback !== 'none'" class="s effect">{{ t(`incoming.youSaid.${item.feedback}`) }}</p>
    </article>
    </TransitionGroup>
    <button v-if="items.length > limit" class="link more" type="button" @click="all = !all">{{ all ? t('incoming.showFewer') : t('incoming.showAll', { n: items.length }) }}</button>
  </section>
</template>

<style scoped>
.feed { padding-block-end: 8px; }
.feed-h { display: flex; gap: 8px; align-items: center; min-block-size: 26px; }
.feed-h > :first-child { margin-inline-end: auto; }
.count { text-transform: none; letter-spacing: 0; font-weight: 500; }
.empty-line { margin: 0 0 8px; }
.in { display: flex; flex-direction: column; gap: 4px; padding-block: 12px; border-block-start: 1px solid var(--grid); }
.in-meta { align-items: center; }
.actor { max-inline-size: 160px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.in-title { background: none; border: 0; padding: 0; font: inherit; font-weight: 600; color: var(--ink); text-align: start; cursor: pointer; }
button.in-title:hover { color: var(--link); }
.outcome { font-weight: 600; color: var(--ink-2); }
.in[data-outcome='ignored'] .in-title { color: var(--muted); font-weight: 500; }
.done-in { display: flex; flex-wrap: wrap; gap: 6px; align-items: center; }
.acts { display: flex; flex-wrap: wrap; gap: 6px; margin-block-start: 2px; }
.act { block-size: 28px; padding-inline: 10px; border-radius: 999px; border: 1px solid var(--line-2); background: var(--surface); font: inherit; font-size: 12px; font-weight: 500; color: var(--ink-2); cursor: pointer; }
.act:hover { background: var(--hover); color: var(--ink); }
.act:disabled { opacity: 0.6; cursor: default; }
.effect { margin: 2px 0 0; color: var(--constant-ink); }
.more { margin-block: 4px 8px; }
@media (max-width: 720px) {
  .act { block-size: 36px; padding-inline: 14px; }
}
</style>
