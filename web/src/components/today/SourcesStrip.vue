<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { isAdmin } from '../../api/auth'
import type { SourceStatus } from '../../api/incoming'
import { useProviders } from '../../composables/useProviders'
import { ago, connectionState, stateChip } from '../../lib/connections'
import { currentUser } from '../../session'
import ProviderIcon from '../sources/ProviderIcon.vue'

/**
 * Today's Sources strip: each connected source with its last sync and any error, how much came in today, and a link
 * to connect more. Org sources (CRM, webhooks) show too when they sent the person something today; for an admin they
 * link to Admin → Connector apps, where they're managed.
 */
const props = defineProps<{ sources: SourceStatus[]; now: Date }>()
const { t, locale } = useI18n()
const providers = useProviders()

const shown = computed(() => props.sources.filter((s) => (s.scope === 'user' ? s.connected : s.connected && s.today.received > 0)))
const where = (s: SourceStatus) => ({ name: s.scope === 'org' && isAdmin(currentUser.value) ? 'settings-connector-apps' : 'settings-connections' })
const line = (s: SourceStatus) => {
  const state = connectionState(s)
  if (state === 'needsAttention') return t('sources.reconnect')
  if (state === 'error') return t('sources.syncFailed')
  return s.lastSyncAt ? t('sources.synced', { when: ago(s.lastSyncAt, props.now, locale.value) }) : t('sources.waiting')
}
</script>

<template>
  <section class="strip" :aria-label="t('sources.label')">
    <span class="ch strip-h">{{ t('sources.title') }}</span>
    <template v-if="shown.length">
      <RouterLink v-for="s in shown" :key="s.provider" class="src" :class="stateChip(connectionState(s)).cls" :to="where(s)"
        :title="s.error ?? undefined">
        <ProviderIcon :provider="s.provider" :icon="providers.icon(s.provider)" size="sm" />
        <span class="src-text">
          <span class="src-name">{{ providers.name(s.provider) }}</span>
          <span class="s">{{ line(s) }}<template v-if="s.today.received"> · {{ t('sources.inToday', { n: s.today.received }) }}</template></span>
        </span>
      </RouterLink>
    </template>
    <span v-else class="s">{{ t('sources.none') }}</span>
    <RouterLink class="more" :to="{ name: 'settings-connections' }">{{ shown.length ? t('sources.connectMore') : t('sources.connectFirst') }}</RouterLink>
  </section>
</template>

<style scoped>
.strip { display: flex; flex-wrap: wrap; align-items: center; gap: 8px 12px; margin-block-end: 16px; }
.strip-h { margin: 0; }
.src { display: inline-flex; align-items: center; gap: 8px; padding-block: 4px; padding-inline: 4px 12px; border: 1px solid var(--line); border-radius: 10px; background: var(--surface); color: var(--ink); text-decoration: none; }
.src:hover { color: var(--ink); border-color: var(--line-2); }
.src.warn { border-color: var(--shoulder-line); background: var(--shoulder-b); }
.src-text { display: flex; flex-direction: column; line-height: 1.25; }
.src-name { font-weight: 600; font-size: 13px; }
.more { font-size: 13px; font-weight: 500; }
@media (max-width: 720px) {
  .strip { flex-wrap: nowrap; overflow-x: auto; padding-block-end: 4px; }
  .src, .more { flex: none; }
}
</style>
