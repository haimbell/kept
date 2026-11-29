<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { loc } from '../../api/sources'
import { providerIcon } from '../../composables/useProviders'
import { ago, connectAction, stateChip, type SourceRow } from '../../lib/connections'
import ProviderIcon from './ProviderIcon.vue'

/**
 * One source on Connections (design: .cn): icon, name, what it reads in a line, its state chip, last sync or the
 * error, and the next step: review and connect (consent first), connect, sync now, reconnect or disconnect.
 */
const props = withDefaults(
  defineProps<{
    row: SourceRow
    now?: Date
    busy?: boolean
    note?: string | null
    appName?: string | null
    /** The viewer is an admin who can set up the missing app on this page: offer that instead of "ask your admin". */
    canSetUp?: boolean
  }>(),
  { now: () => new Date(), busy: false, note: null, appName: null, canSetUp: false },
)
const emit = defineEmits<{ connect: []; sync: []; disconnect: []; setup: [] }>()
const { t, locale } = useI18n()

const info = computed(() => props.row.info)
const status = computed(() => props.row.status)
const chip = computed(() => stateChip(props.row.state))
const action = computed(() => connectAction(info.value))
const name = computed(() => loc(info.value.name, locale.value))
const connected = computed(() => props.row.state !== 'notConnected')
</script>

<template>
  <div class="cn" :data-state="row.state" :data-provider="info.provider">
    <div class="hd">
      <ProviderIcon :provider="info.provider" :icon="providerIcon(info.icon)" />
      <div class="hd-text">
        <div class="t">{{ name }}</div>
        <div v-if="loc(info.summary, locale)" class="s">{{ loc(info.summary, locale) }}</div>
      </div>
      <span class="chip state" :class="chip.cls">{{ t(chip.key) }}</span>
    </div>

    <div v-if="connected" class="s">
      <template v-if="row.state === 'needsAttention'">{{ t('connections.signInAgain') }}</template>
      <template v-else-if="status?.lastSyncAt">{{ t('connections.lastSync', { when: ago(status.lastSyncAt, now, locale) }) }}</template>
      <template v-else>{{ t('connections.firstSync') }}</template>
      <template v-if="status?.displayName"> · {{ status.displayName }}</template>
    </div>
    <p v-if="status?.error" class="s err" role="alert">{{ t('connections.error', { error: status.error }) }}</p>
    <div v-if="connected && status && status.today.received > 0" class="s">
      {{ t('connections.todayCounts', { received: status.today.received, created: status.today.created + status.today.linked }) }}
    </div>
    <div v-if="note && !connected" class="s">{{ note }}</div>

    <details v-if="info.reads.length" class="reads">
      <summary class="s">{{ t('connections.whatItReads') }}</summary>
      <ul>
        <li v-for="(r, i) in info.reads" :key="i">{{ loc(r, locale) }}</li>
      </ul>
    </details>

    <div class="acts">
      <template v-if="!connected || row.state === 'needsAttention'">
        <RouterLink v-if="action === 'consent'" class="btn pri" :to="{ name: 'settings-consent', query: { provider: info.provider } }">
          {{ connected ? t('connections.reconnect') : t('connections.reviewAndConnect') }}
        </RouterLink>
        <button v-else-if="action === 'connect'" class="btn" :class="{ pri: connected }" type="button" :disabled="busy" @click="emit('connect')">
          {{ connected ? t('connections.reconnect') : t('connections.connect') }}
        </button>
        <button v-else-if="action === 'unavailable' && canSetUp" class="btn pri" type="button" @click="emit('setup')">{{ t('connections.setUpApp', { app: appName ?? name }) }}</button>
        <span v-else-if="action === 'unavailable'" class="s">{{ t('connections.appMissing', { app: appName ?? name }) }}</span>
      </template>
      <template v-if="connected && status?.connectionId">
        <button v-if="row.state !== 'needsAttention'" class="btn" type="button" :disabled="busy" @click="emit('sync')">{{ t('connections.syncNow') }}</button>
        <button class="btn" type="button" :disabled="busy" @click="emit('disconnect')">{{ t('connections.disconnect') }}</button>
      </template>
    </div>
  </div>
</template>

<style scoped>
.cn { background: var(--surface); border: 1px solid var(--line); border-radius: var(--radius); padding: 16px; display: flex; flex-direction: column; gap: 10px; min-inline-size: 0; }
.hd { display: flex; align-items: center; gap: 12px; }
.hd-text { min-inline-size: 0; flex: 1 1 auto; }
.state { margin-inline-start: auto; }
.err { color: var(--error); margin: 0; overflow-wrap: anywhere; }
.reads summary { cursor: pointer; }
.reads ul { margin: 6px 0 0; padding-inline-start: 18px; display: flex; flex-direction: column; gap: 4px; font-size: 13px; }
.acts { display: flex; flex-wrap: wrap; gap: 8px; align-items: center; }
.acts:empty { display: none; }
</style>
