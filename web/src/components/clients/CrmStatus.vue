<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { ClientsCrm } from '../../api/clients'
import { ago } from '../../lib/connections'

/**
 * The quiet line over the client list: what came from the CRM, the tier field (named or found), when the background
 * sync last ran and a "Sync now" for the impatient. The first sync and a failed one say so; a CRM with no tier field
 * gets a note that tiers are optional, never a step to finish.
 */
const props = defineProps<{ crm: ClientsCrm; provider: string; syncing: boolean; now: Date }>()
defineEmits<{ sync: [] }>()
const { t, locale } = useI18n()

const synced = computed(() => (props.crm.lastSyncedAt ? ago(props.crm.lastSyncedAt, props.now, locale.value) : null))
const field = computed(() =>
  props.crm.tierField ? t(props.crm.tierFieldDetected ? 'clients.tierFieldDetected' : 'clients.tierField', { field: props.crm.tierField }) : null,
)
</script>

<template>
  <div class="crm-status">
    <p class="s line">
      <template v-if="synced">{{ t('clients.fromCrm', { n: crm.companies, provider }, crm.companies) }}</template>
      <template v-if="synced && field"> · <span dir="auto">{{ field }}</span></template>
      <template v-if="synced"> · {{ t('clients.synced', { when: synced }) }} · </template>
      <button class="link sync" type="button" :disabled="syncing" @click="$emit('sync')">{{ syncing ? t('clients.refreshing') : t('clients.refresh') }}</button>
    </p>
    <p v-if="!crm.lastSyncedAt" class="card note first" role="status">{{ t('clients.firstSync', { provider }) }}</p>
    <p v-else-if="crm.lastError" class="s err">{{ t('clients.syncError', { error: crm.lastError }) }}</p>
    <section v-if="crm.lastSyncedAt && !crm.tierField && crm.companies > 0" class="card note optional">
      <p class="nt">{{ t('clients.noTierField.title') }}</p>
      <p class="s">
        {{ t('clients.noTierField.body', { provider }) }}
        <RouterLink :to="{ name: 'settings-connector-apps' }">{{ t('clients.noTierField.link') }}</RouterLink>
      </p>
    </section>
  </div>
</template>

<style scoped>
.crm-status { display: flex; flex-direction: column; gap: 10px; }
.line { margin: 4px 0 0; }
.sync { margin: 0; padding: 0; font: inherit; }
.note { margin: 0; padding: 14px 16px; }
.first { background: var(--deadline-bg); border-color: var(--focus); }
.optional { display: flex; flex-direction: column; gap: 4px; }
.optional .nt { margin: 0; font-weight: 600; }
.optional .s { margin: 0; }
.err { margin: 0; color: var(--risk); }
</style>
