<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import { isAdmin } from '../../api/auth'
import type { SourceStatus } from '../../api/incoming'
import { useProviders } from '../../composables/useProviders'
import { ago, connectionState, stateChip } from '../../lib/connections'
import { currentUser } from '../../session'
import Icon from '../Icon.vue'
import ProviderIcon from '../sources/ProviderIcon.vue'

/**
 * Today's sources, quietly, in the Incoming card's header: one small icon per connected source with a status dot
 * (green synced, amber sign in again, red sync failed); its name, last sync and how much came in today are in its
 * tooltip and accessible name. Then "+" to connect more. Org sources (CRM, webhooks) link to Admin → Connector apps
 * for an admin. Pass only visibleSources(); with none, Today shows SourcesHint instead.
 */
const props = defineProps<{ sources: SourceStatus[]; now: Date }>()
const { t, locale } = useI18n()
const providers = useProviders()

const where = (s: SourceStatus) => ({ name: s.scope === 'org' && isAdmin(currentUser.value) ? 'settings-connector-apps' : 'settings-connections' })
function line(s: SourceStatus) {
  const state = connectionState(s)
  const base =
    state === 'needsAttention' ? t('sources.reconnect')
    : state === 'error' ? t('sources.syncFailed')
    : s.lastSyncAt ? t('sources.synced', { when: ago(s.lastSyncAt, props.now, locale.value) })
    : t('sources.waiting')
  return s.today.received ? `${base} · ${t('sources.inToday', { n: s.today.received })}` : base
}
const label = (s: SourceStatus) => t('sources.statusLabel', { name: providers.name(s.provider), state: line(s) })
</script>

<template>
  <span class="srcs" role="group" :aria-label="t('sources.label')">
    <RouterLink v-for="s in sources" :key="s.provider" class="src" :class="stateChip(connectionState(s)).cls" :to="where(s)" :aria-label="label(s)"
      :title="s.error ? `${label(s)} · ${s.error}` : label(s)">
      <ProviderIcon :provider="s.provider" :icon="providers.icon(s.provider)" size="sm" />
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
