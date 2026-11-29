<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { ClientRow, Tier } from '../../api/clients'
import { allOnPage, overridesCrm, sourceKey } from '../../lib/clients'
import TierChip from './TierChip.vue'
import TierChips from './TierChips.vue'

/**
 * The clients on one page (design: Clients): a checkbox, the company and its domains, the account owner, contacts
 * and recent threads, the tier picker and where the tier came from. With rows selected, a bar sets them all at once.
 */
const props = withDefaults(defineProps<{ rows: ClientRow[]; tiers: Tier[]; selected: string[]; busy?: boolean }>(), { busy: false })
const emit = defineEmits<{
  toggle: [id: string]
  togglePage: []
  pick: [id: string, tier: string]
  clear: [id: string]
  bulkPick: [tier: string]
  bulkClear: []
  deselect: []
}>()
const { t } = useI18n()

const pageIds = computed(() => props.rows.map((r) => r.id))
const pageSelected = computed(() => allOnPage(props.selected, pageIds.value))
</script>

<template>
  <div v-if="selected.length" class="bulk" role="region" :aria-label="t('clients.bulkLabel')">
    <b>{{ t('clients.bulkTitle', { n: selected.length }, selected.length) }}</b>
    <TierChips :tiers="tiers" :value="null" :label="t('clients.bulkTitle', { n: selected.length }, selected.length)" :disabled="busy" @pick="(tier) => emit('bulkPick', tier)" />
    <button class="link" type="button" :disabled="busy" @click="emit('bulkClear')">{{ t('clients.bulkClear') }}</button>
    <span class="spacer"></span>
    <button class="link" type="button" @click="emit('deselect')">{{ t('clients.deselect') }}</button>
  </div>

  <div class="card rows">
    <div class="row head">
      <label class="check"><input type="checkbox" :checked="pageSelected" :aria-label="t('clients.selectPage')" @change="emit('togglePage')" /></label>
      <span class="who">{{ t('clients.col.client') }}</span>
      <span class="owner">{{ t('clients.col.owner') }}</span>
      <span class="num">{{ t('clients.col.contacts') }}</span>
      <span class="pick">{{ t('clients.col.tier') }}</span>
    </div>
    <div v-for="r in rows" :key="r.id" class="row" :class="{ sel: selected.includes(r.id), untiered: !r.tier }" :data-id="r.id">
      <label class="check"><input type="checkbox" :checked="selected.includes(r.id)" :aria-label="t('clients.select', { name: r.name })" @change="emit('toggle', r.id)" /></label>
      <span class="who">
        <span class="name">{{ r.name }}</span>
        <span v-if="r.domains.length" class="domains s" dir="ltr">{{ r.domains.join(' · ') }}</span>
      </span>
      <span class="owner s">{{ r.ownerName ?? t('clients.noOwner') }}</span>
      <span class="num s">
        {{ t('clients.contacts', { n: r.contacts }, r.contacts) }}
        <template v-if="r.threads"> · {{ t('clients.threads', { n: r.threads }, r.threads) }}</template>
      </span>
      <span class="pick">
        <TierChips :tiers="tiers" :value="r.tier" :label="t('clients.tierFor', { name: r.name })" :disabled="busy" @pick="(tier) => emit('pick', r.id, tier)" />
        <span class="src">
          <span class="chip source" :data-source="r.source">{{ t(sourceKey(r.source)) }}</span>
          <span v-if="overridesCrm(r)" class="s">{{ t('clients.crmSays') }} <TierChip :tiers="tiers" :name="r.crmTier!" /></span>
          <button v-if="r.source === 'kept'" class="link" type="button" :disabled="busy" @click="emit('clear', r.id)">
            {{ r.crmTier ? t('clients.useCrm') : r.ruleTier ? t('clients.useRule') : t('clients.clear') }}
          </button>
        </span>
      </span>
    </div>
  </div>
</template>

<style scoped>
.bulk {
  position: sticky; inset-block-start: 0; z-index: 1; display: flex; flex-wrap: wrap; align-items: center; gap: 10px 14px;
  padding: 10px 14px; margin-block-end: 10px; border-radius: var(--radius-sm);
  background: var(--deadline-bg); border: 1px solid var(--focus); color: var(--due-ink); font-size: 13px;
}
.bulk .link { margin: 0; }
.rows { padding: 0; overflow: hidden; }
.row { display: flex; flex-wrap: wrap; align-items: center; gap: 8px 14px; padding: 10px 14px; border-block-start: 1px solid var(--line-soft); border-inline-start: 3px solid transparent; }
.row.head { border-block-start: 0; font-size: 12px; font-weight: 600; color: var(--muted); text-transform: uppercase; letter-spacing: 0.04em; background: var(--bg); }
.row.untiered:not(.head) { border-inline-start-color: var(--risk-bg); }
.row.sel { background: var(--deadline-bg); border-inline-start-color: var(--accent); }
.check { display: inline-flex; flex: none; }
.check input { inline-size: 16px; block-size: 16px; margin: 0; }
.who { flex: 2 1 200px; min-inline-size: 0; display: flex; flex-direction: column; gap: 2px; }
.name { font-weight: 600; }
.domains { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; text-align: start; }
.owner { flex: 1 1 120px; min-inline-size: 0; }
.num { flex: 1 1 110px; }
.pick { flex: 3 1 300px; display: flex; flex-direction: column; gap: 6px; align-items: flex-start; }
.head .pick { flex-direction: row; }
.src { display: inline-flex; flex-wrap: wrap; align-items: center; gap: 8px; }
.src .link { margin: 0; font-size: 12px; }
.source { block-size: 20px; font-size: 11px; padding-inline: 6px; }
.source[data-source='kept'] { background: var(--strict-bg); color: var(--strict-ink); }
.source[data-source='crm'] { background: var(--constant-bg); color: var(--constant-ink); }
.source[data-source='rule'] { background: var(--due-bg); color: var(--due-ink); }
.source[data-source='none'] { background: var(--risk-bg); color: var(--risk-ink); }
@media (max-width: 720px) {
  .row.head .owner, .row.head .num, .row.head .pick { display: none; }
}
</style>
