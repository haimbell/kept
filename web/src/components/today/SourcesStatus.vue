<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { isAdmin } from '../../api/auth'
import type { SourceStatus } from '../../api/incoming'
import { useProviders } from '../../composables/useProviders'
import { ago, connectionState, stateChip } from '../../lib/connections'
import { stripEntries, type StripEntry } from '../../lib/gallery'
import { currentUser } from '../../session'
import Icon from '../Icon.vue'
import ProviderIcon from '../sources/ProviderIcon.vue'

/**
 * Today's sources, quietly, in the Incoming card's header: one small icon per connected source with a status dot
 * (green synced, amber sign in again, red sync failed); its name, last sync and how much came in today are in its
 * tooltip and accessible name. Then "+" to connect more. Org sources (CRM, webhooks) link to Admin → Connector apps
 * for an admin. A source with several accounts (a work and a personal Gmail) has one icon per account, named by its
 * label, so "Reconnect maya@gmail.com" says which one. Pass only visibleSources(); with none, Today shows SourcesHint instead.
 */
const props = defineProps<{ sources: SourceStatus[]; now: Date }>()
const { t, locale } = useI18n()
const providers = useProviders()

const where = (s: SourceStatus) => ({ name: s.scope === 'org' && isAdmin(currentUser.value) ? 'settings-connector-apps' : 'settings-connections' })
const entries = computed(() => stripEntries(props.sources))
function line(s: SourceStatus, account: StripEntry['account'] = null) {
  const state = connectionState(s)
  const base =
    state === 'needsAttention' && account ? t('sources.reconnectAccount', { account: account.displayName })
    : state === 'needsAttention' ? t('sources.reconnect')
    : state === 'error' ? t('sources.syncFailed')
    : s.lastSyncAt ? t('sources.synced', { when: ago(s.lastSyncAt, props.now, locale.value) })
    : t('sources.waiting')
  return s.today.received ? `${base} · ${t('sources.inToday', { n: s.today.received })}` : base
}
const name = (e: StripEntry) => (e.account?.label && (e.source.accounts?.length ?? 0) > 1 ? `${providers.name(e.source.provider)} · ${e.account.label}` : providers.name(e.source.provider))
const label = (e: StripEntry) => t('sources.statusLabel', { name: name(e), state: line(e.source, e.account) })
</script>

<template>
  <span class="srcs" role="group" :aria-label="t('sources.label')">
    <RouterLink v-for="e in entries" :key="e.key" class="src" :class="stateChip(connectionState(e.source)).cls" :to="where(e.source)" :aria-label="label(e)"
      :title="e.source.error && e.source.error !== 'reconnect' ? `${label(e)} · ${e.source.error}` : label(e)">
      <ProviderIcon :provider="e.source.provider" :icon="providers.icon(e.source.provider)" size="sm" />
      <span class="dot" aria-hidden="true"></span>
    </RouterLink>
    <RouterLink class="src add" :to="{ name: 'settings-connections' }" :aria-label="t('sources.connectMoreLabel')" :title="t('sources.connectMoreLabel')">
      <Icon name="plus" :stroke="2" />
    </RouterLink>
  </span>
</template>

<style scoped>
.srcs { display: inline-flex; align-items: center; gap: 6px; text-transform: none; letter-spacing: 0; }
.src { position: relative; display: inline-flex; border-radius: 6px; color: var(--muted); text-decoration: none; }
.src:hover { box-shadow: 0 0 0 2px var(--focus); }
.src :deep(.pi.sm) { inline-size: 24px; block-size: 24px; }
.src :deep(.pi.sm svg) { inline-size: 14px; block-size: 14px; }
.dot {
  position: absolute; inset-block-end: -2px; inset-inline-end: -2px; inline-size: 9px; block-size: 9px; border-radius: 50%; box-sizing: border-box;
  border: 2px solid var(--surface); background: var(--faint);
}
.src.ok .dot { background: var(--ok); }
.src.warn .dot { background: var(--warn); }
.src.err .dot { background: var(--danger); }
.add { align-items: center; justify-content: center; inline-size: 24px; block-size: 24px; box-sizing: border-box; border: 1px dashed var(--line-2); }
.add:hover { color: var(--link); border-color: var(--accent-mid); box-shadow: none; }
.add svg { inline-size: 14px; block-size: 14px; }
</style>
