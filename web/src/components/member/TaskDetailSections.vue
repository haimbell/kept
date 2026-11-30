<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { SourceContent, TaskPanel } from '../../api/member'
import { formatSlot } from '../../lib/moveSlots'
import { formatTime, todayIn } from '../../lib/time'
import ProviderIcon from '../sources/ProviderIcon.vue'
import SampleLinkChip from '../sample/SampleLinkChip.vue'
import { isSampleUrl } from '../../lib/sample'

/**
 * The task panel's detail sections (design: Block): What (each source's own content, read live for the owner),
 * Client (company, tier and where it came from, account owner, last email, the CRM record), Links (every place it
 * lives) and People. A section only shows when it has something. Outside text is rendered as text, never HTML.
 */
const props = defineProps<{ panel: TaskPanel; sources: SourceContent[] | null; loading: boolean; timeZone: string }>()
const { t, te, locale } = useI18n()

const names: Record<string, string> = {
  gmail: 'Gmail', 'gmail-shared': 'Gmail', slack: 'Slack', github: 'GitHub', jira: 'Jira', confluence: 'Confluence', twenty: 'Twenty',
  'google-calendar': 'Google Calendar', webhook: 'Webhook',
}
const nameOf = (provider: string) => names[provider] ?? provider

const when = (instant: string) =>
  todayIn(props.timeZone, new Date(instant)) === todayIn(props.timeZone) ? t('task.todayAt', { time: formatTime(instant, props.timeZone, locale.value) }) : formatSlot(instant, props.timeZone, locale.value)

const stateText = (s: string) => (te(`task.details.state.${s}`) ? t(`task.details.state.${s}`) : s)
const fieldLabel = (l: string) => (te(`task.details.fields.${l}`) ? t(`task.details.fields.${l}`) : l)
const fieldValue = (label: string, value: string) => (label === 'due' ? when(value) : value)

const client = computed(() => props.panel.client ?? null)
const links = computed(() => props.panel.links ?? [])
const people = computed(() => props.panel.people ?? [])
const what = computed(() => props.sources ?? [])
const showWhat = computed(() => props.loading || what.value.length > 0)
const empty = computed(() => !showWhat.value && !client.value && !links.value.length && !people.value.length && !props.panel.notes)
</script>

<template>
  <section v-if="showWhat" class="dsec" data-section="what">
    <p class="ch">{{ t('task.details.what') }}</p>
    <p v-if="loading && !what.length" class="s muted">{{ t('task.details.whatLoading', { source: nameOf(panel.links?.[0]?.provider ?? panel.sources[0]?.kind ?? '') }) }}</p>
    <article v-for="(src, i) in what" :key="i" class="src" :data-status="src.status">
      <div class="src-head">
        <ProviderIcon :provider="src.provider" size="sm" />
        <div class="grow">
          <b v-if="src.title" dir="auto">{{ src.title }}</b>
          <span class="s muted">
            <template v-if="src.from">{{ t('task.details.from', { who: src.from }) }}</template>
            <template v-if="src.channel"> · {{ src.channel }}</template>
            <template v-if="src.at"> · {{ when(src.at) }}</template>
          </span>
        </div>
        <span v-if="src.state" class="chip">{{ stateText(src.state) }}</span>
        <span v-if="src.review" class="chip" :class="{ due: src.review === 'changesRequested' }">{{ t(`task.details.review.${src.review}`) }}</span>
      </div>
      <p v-if="src.text" class="body" dir="auto">{{ src.text }}</p>
      <div v-if="src.labels?.length" class="kv"><span class="muted">{{ t('task.details.labels') }}</span><span class="chips end"><span v-for="l in src.labels" :key="l" class="tg">{{ l }}</span></span></div>
      <div v-if="src.assignees?.length" class="kv"><span class="muted">{{ t('task.details.assignees') }}</span><span>{{ src.assignees.join(', ') }}</span></div>
      <div v-if="src.reviewers?.length" class="kv"><span class="muted">{{ t('task.details.reviewers') }}</span><span>{{ src.reviewers.join(', ') }}</span></div>
      <div v-for="f in src.fields ?? []" :key="f.label" class="kv"><span class="muted">{{ fieldLabel(f.label) }}</span><span dir="auto">{{ fieldValue(f.label, f.value) }}</span></div>
      <div class="src-foot s">
        <span v-if="src.replies != null && src.replies > 0" class="muted">{{ t('task.details.replies', src.replies) }}</span>
        <span v-if="src.status === 'failed'" class="error" role="status">{{ t('task.details.whatFailed', { source: nameOf(src.provider) }) }}</span>
        <span v-else-if="src.status === 'stored'" class="muted">{{ t('task.details.whatStored', { source: nameOf(src.provider) }) }}</span>
        <span class="spacer"></span>
        <SampleLinkChip v-if="isSampleUrl(src.url)" />
        <a v-else-if="src.url" :href="src.url" target="_blank" rel="noopener noreferrer">{{ t('task.details.openIn', { source: nameOf(src.provider) }) }} ↗</a>
      </div>
    </article>
  </section>

  <section v-if="client" class="dsec" data-section="client">
    <p class="ch">{{ t('task.details.client') }}</p>
    <div class="kvs">
      <div class="kv"><span class="muted">{{ t('task.details.client') }}</span><b dir="auto">{{ client.name }}<span v-if="client.domain && client.domain !== client.name" class="s muted"> · {{ client.domain }}</span></b></div>
      <div v-if="client.tier" class="kv"><span class="muted">{{ t('task.details.tier') }}</span><span>{{ client.tier }}<span v-if="client.tierSource !== 'none'" class="s muted"> · {{ t(`task.details.tierFrom.${client.tierSource}`) }}</span></span></div>
      <div v-if="client.contact" class="kv"><span class="muted">{{ t('task.details.contact') }}</span><span dir="auto">{{ client.contact }}</span></div>
      <div v-if="client.ownerName" class="kv"><span class="muted">{{ t('task.details.accountOwner') }}</span><span>{{ client.ownerName }}</span></div>
      <div v-if="client.lastContactAt" class="kv"><span class="muted">{{ t('task.details.lastContact') }}</span><span>{{ when(client.lastContactAt) }}</span></div>
    </div>
    <SampleLinkChip v-if="isSampleUrl(client.url)" />
    <a v-else-if="client.url" class="btn sm" :href="client.url" target="_blank" rel="noopener noreferrer"><ProviderIcon provider="twenty" icon="crm" size="xs" /> {{ t('task.details.openInCrm') }} ↗</a>
  </section>

  <section v-if="links.length" class="dsec" data-section="links">
    <p class="ch">{{ t('task.details.links') }}</p>
    <div class="links">
      <template v-for="l in links" :key="l.url">
        <SampleLinkChip v-if="isSampleUrl(l.url)" :label="l.label" />
        <a v-else class="lk" :href="l.url" target="_blank" rel="noopener noreferrer"><ProviderIcon :provider="l.provider" size="xs" /><span dir="auto">{{ l.label }}</span></a>
      </template>
    </div>
  </section>

  <section v-if="people.length" class="dsec" data-section="people">
    <p class="ch">{{ t('task.details.people') }}</p>
    <div class="kvs">
      <div v-for="(p, i) in people" :key="i" class="kv"><span class="muted">{{ t(`task.details.role.${p.role}`) }}</span><span dir="auto">{{ p.name }}<span v-if="p.detail" class="s muted"> · {{ p.detail }}</span></span></div>
    </div>
  </section>

  <section v-if="panel.notes" class="dsec" data-section="notes">
    <p class="ch">{{ t('task.details.notes') }}</p>
    <p class="body" dir="auto">{{ panel.notes }}</p>
  </section>

  <p v-if="empty" class="s muted" data-section="empty">{{ t('task.details.nothingYet') }}</p>
</template>

<style scoped>
.dsec { display: flex; flex-direction: column; gap: 8px; }
.dsec .ch { margin: 0; }
.dsec p { margin: 0; }
.src { border: 1px solid var(--line); border-radius: 10px; padding: 12px; display: flex; flex-direction: column; gap: 8px; }
.src[data-status='failed'] { border-style: dashed; }
.src-head { display: flex; align-items: flex-start; gap: 10px; }
.src-head .grow { flex: 1 1 0; min-inline-size: 0; display: flex; flex-direction: column; gap: 2px; }
.body { white-space: pre-line; font-size: 13px; line-height: 1.5; overflow-wrap: anywhere; }
.src-foot { display: flex; align-items: center; gap: 8px; flex-wrap: wrap; }
.spacer { flex: 1 1 auto; }
.kv > span:last-child, .kv > b:last-child { text-align: end; }
.chips.end { justify-content: flex-end; }
.tg { block-size: 22px; padding-inline: 7px; font-size: 12px; }
.links { display: flex; flex-wrap: wrap; gap: 8px; }
.lk { display: inline-flex; align-items: center; gap: 6px; min-block-size: 26px; padding-inline: 8px; border: 1px solid var(--line); border-radius: 6px; text-decoration: none; color: var(--ink-2); font-size: 12px; max-inline-size: 100%; }
.lk span { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.dsec > .btn { align-self: flex-start; display: inline-flex; align-items: center; gap: 6px; }
</style>
