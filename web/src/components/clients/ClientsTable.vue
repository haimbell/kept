<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import type { ClientRow, Tier } from '../../api/clients'
import { allOnPage, overridesCrm, sourceKey } from '../../lib/clients'
import TierChip from './TierChip.vue'
import TierChips from './TierChips.vue'

/**
 * Clients, one per row (design: Clients): an optional checkbox, the company and its domains, the account owner,
 * contacts and recent threads, and the tier in effect with where it came from (Kept, the CRM or a domain rule). Most
 * clients have no tier and that is normal, so their row stays quiet. The picker opens on demand ("Set a tier",
 * "Override", "Change"), and a tier set in Kept can be handed back to the CRM or the rule. With rows selected, a bar
 * sets them all at once.
 */
const props = withDefaults(defineProps<{ rows: ClientRow[]; tiers: Tier[]; selected?: string[]; busy?: boolean; selectable?: boolean }>(), {
  selected: () => [],
  busy: false,
  selectable: true,
})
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
/** The one row whose picker is open. */
const editing = ref<string | null>(null)

function pick(id: string, tier: string) {
  editing.value = null
  emit('pick', id, tier)
}

/** The on-demand action: set a first tier, override the CRM's or a rule's, or change the one set in Kept. */
const actionKey = (r: ClientRow) => (r.source === 'kept' ? 'clients.change' : r.tier ? 'clients.override' : 'clients.setTier')
</script>

<template>
  <div v-if="selectable && selected.length" class="bulk" role="region" :aria-label="t('clients.bulkLabel')">
    <b>{{ t('clients.bulkTitle', { n: selected.length }, selected.length) }}</b>
    <TierChips :tiers="tiers" :value="null" :label="t('clients.bulkTitle', { n: selected.length }, selected.length)" :disabled="busy" @pick="(tier) => emit('bulkPick', tier)" />
    <button class="link" type="button" :disabled="busy" @click="emit('bulkClear')">{{ t('clients.bulkClear') }}</button>
    <span class="spacer"></span>
    <button class="link" type="button" @click="emit('deselect')">{{ t('clients.deselect') }}</button>
  </div>

  <div class="card rows">
    <div class="row head">
      <label v-if="selectable" class="check"><input type="checkbox" :checked="pageSelected" :aria-label="t('clients.selectPage')" @change="emit('togglePage')" /></label>
      <span class="who">{{ t('clients.col.client') }}</span>
      <span class="owner">{{ t('clients.col.owner') }}</span>
      <span class="num">{{ t('clients.col.contacts') }}</span>
      <span class="tier">{{ t('clients.col.tier') }}</span>
    </div>
    <div v-for="r in rows" :key="r.id" class="row" :class="{ sel: selected.includes(r.id) }" :data-id="r.id">
      <label v-if="selectable" class="check"><input type="checkbox" :checked="selected.includes(r.id)" :aria-label="t('clients.select', { name: r.name })" @change="emit('toggle', r.id)" /></label>
      <span class="who">
        <span class="name">{{ r.name }}</span>
        <span v-if="r.domains.length" class="domains s" dir="ltr">{{ r.domains.join(' · ') }}</span>
      </span>
      <span class="owner s">{{ r.ownerName ?? t('clients.noOwner') }}</span>
      <span class="num s">
        {{ t('clients.contacts', { n: r.contacts }, r.contacts) }}
        <template v-if="r.threads"> · {{ t('clients.threads', { n: r.threads }, r.threads) }}</template>
      </span>
      <span class="tier">
        <span class="now">
          <template v-if="r.tier">
            <TierChip :tiers="tiers" :name="r.tier" />
            <span class="chip source" :data-source="r.source">{{ t(sourceKey(r.source)) }}</span>
          </template>
          <span v-else class="s quiet" data-no-tier>{{ t('clients.source.none') }}</span>
          <span v-if="overridesCrm(r)" class="s">{{ t('clients.crmSays') }} <TierChip :tiers="tiers" :name="r.crmTier!" /></span>
        </span>
        <span class="acts">
          <button class="link" type="button" :disabled="busy" :aria-expanded="editing === r.id" data-override @click="editing = editing === r.id ? null : r.id">
            {{ editing === r.id ? t('clients.cancel') : t(actionKey(r)) }}
          </button>
          <button v-if="r.source === 'kept'" class="link" type="button" :disabled="busy" @click="emit('clear', r.id)">
            {{ r.crmTier ? t('clients.useCrm') : r.ruleTier ? t('clients.useRule') : t('clients.clear') }}
          </button>
        </span>
        <TierChips v-if="editing === r.id" :tiers="tiers" :value="r.keptTier" :label="t('clients.tierFor', { name: r.name })" :disabled="busy" @pick="(tier) => pick(r.id, tier)" />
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
.row.sel { background: var(--deadline-bg); border-inline-start-color: var(--accent); }
.check { display: inline-flex; flex: none; }
.check input { inline-size: 16px; block-size: 16px; margin: 0; }
.who { flex: 2 1 200px; min-inline-size: 0; display: flex; flex-direction: column; gap: 2px; }
.name { font-weight: 600; }
.domains { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; text-align: start; }
.owner { flex: 1 1 120px; min-inline-size: 0; }
.num { flex: 1 1 110px; }
.tier { flex: 3 1 260px; display: flex; flex-wrap: wrap; align-items: center; gap: 6px 12px; }
.now, .acts { display: inline-flex; flex-wrap: wrap; align-items: center; gap: 6px 8px; }
.acts .link { margin: 0; font-size: 12px; }
.quiet { color: var(--faint); }
.tier :deep(.tiers) { flex-basis: 100%; }
.source { block-size: 20px; font-size: 11px; padding-inline: 6px; }
.source[data-source='kept'] { background: var(--strict-bg); color: var(--strict-ink); }
.source[data-source='crm'] { background: var(--constant-bg); color: var(--constant-ink); }
.source[data-source='rule'] { background: var(--due-bg); color: var(--due-ink); }
@media (max-width: 720px) {
  .row.head .owner, .row.head .num, .row.head .tier { display: none; }
}
</style>
