<script setup lang="ts">
import { liveMotion } from '../../lib/live'
import { shownTitle } from '../../lib/privateTitle'
import { computed, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import type { Attention, AttentionEntry } from '../../composables/useAttention'
import SideDrawer from '../sources/SideDrawer.vue'
import AttentionForms from './AttentionForms.vue'

/**
 * Today's "need you" strip (design: D · Today only): "N need you before they fit into today", one button per item
 * (Claim, Accept, Reschedule, Review; routines are accepted like tasks) and, past three, one for the rest. Each opens the Needs attention form for that
 * item in a drawer; ?attention=<key> keeps it linkable, ?attention=all opens every item plus what was handled today
 * (where the old /attention page now lands). Hidden while nothing needs the person, unless a link asks for the drawer.
 * TodayView owns the state (useAttention), so it can reload it when the plan changes and the other way round.
 */
const props = defineProps<{ a: Attention }>()
const { t } = useI18n()
const route = useRoute()
const router = useRouter()
const attention = props.a

const shownMax = 3
const shown = computed(() => attention.entries.value.slice(0, shownMax))
const more = computed(() => attention.count.value - shown.value.length)

const open = computed(() => (typeof route.query.attention === 'string' && route.query.attention ? route.query.attention : null))
const only = computed(() => (open.value === 'all' ? null : open.value))

function show(key: string) {
  void router.replace({ query: { ...route.query, attention: key } })
}
function close() {
  const rest = { ...route.query }
  delete rest.attention
  void router.replace({ query: rest })
}
// Once the one item in the drawer is handled (or a link named one that is gone), there's nothing left to show.
watch([only, attention.entries], ([key, entries]) => {
  if (key && attention.list.value && !entries.some((e) => e.key === key)) close()
})

// A task waiting for your reply that the drawer shows has been seen: logged once (from its push when the link came from one).
watch([open, attention.list], ([key, list]) => {
  if (!key || !list) return
  const ids = list.toAccept.map((x) => x.task.id).filter((id) => key === 'all' || key === `a:${id}`)
  attention.markSeen(ids, route.query.from === 'push' ? 'push' : 'app')
}, { immediate: true })

function what(e: AttentionEntry) {
  if ((e.kind === 'toAccept' || e.kind === 'routine') && e.from) return t('today.needs.fromWho', { title: e.title, name: e.from })
  if (e.kind === 'missed') return t('today.needs.missedWhat', { title: e.title })
  if (e.kind === 'team' && e.from) return t('today.needs.teamWhat', { title: shownTitle(e.title, t), name: e.from })
  return e.title
}
</script>

<template>
  <Transition name="live" :css="liveMotion">
  <section v-if="attention.count.value > 0" class="needs" :aria-label="t('today.needs.label')">
    <h2 class="needs-t"><span class="n">{{ attention.count.value }}</span> {{ t('today.needs.line', attention.count.value) }}</h2>
    <div class="needs-acts">
      <TransitionGroup name="live" :css="liveMotion">
      <button v-for="e in shown" :key="e.key" type="button" class="need" :data-key="e.key" @click="show(e.key)">
        <span class="verb">{{ t(`today.needs.verb.${e.kind}`) }}</span> · {{ what(e) }}
      </button>
      </TransitionGroup>
      <button v-if="more > 0" type="button" class="need" @click="show('all')"><span class="verb">{{ t('today.needs.more', { n: more }) }}</span></button>
    </div>
  </section>
  </Transition>

  <SideDrawer :open="!!open" :title="t('attention.title')" :subtitle="t('attention.count', { n: attention.count.value }, attention.count.value)" icon="attention" provider="" @close="close">
    <AttentionForms :a="attention" :only="only" />
  </SideDrawer>
</template>

<style scoped>
.needs {
  display: flex; flex-wrap: wrap; align-items: center; gap: 10px 14px; padding: 12px 16px; margin-block-end: 18px;
  border-radius: var(--radius); background: var(--accent-soft); border: 1px solid var(--accent-line);
}
.needs-t { display: flex; align-items: center; gap: 10px; margin: 0; font-family: inherit; font-size: 14px; font-weight: 600; color: var(--accent-ink); }
.n {
  display: inline-flex; align-items: center; justify-content: center; flex: none; inline-size: 28px; block-size: 28px; border-radius: 50%;
  background: var(--accent); color: var(--on-accent); font-size: 13px; font-weight: 700;
}
.needs-acts { display: flex; flex-wrap: wrap; gap: 8px; margin-inline-start: auto; }
.need {
  min-block-size: 36px; padding-inline: 12px; border-radius: var(--radius-sm); border: 1px solid var(--accent-line); background: var(--surface);
  color: var(--ink-2); font: inherit; font-size: 13px; font-weight: 500; cursor: pointer; text-align: start;
}
.need:hover { border-color: var(--accent-mid); }
.verb { color: var(--link); font-weight: 600; }
@media (max-width: 720px) {
  .needs-acts { margin-inline-start: 0; inline-size: 100%; }
  .need { flex: 1 1 100%; }
}
</style>
