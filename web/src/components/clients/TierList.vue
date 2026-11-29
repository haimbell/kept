<script setup lang="ts">
import { ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { clientsApi, tierColours, type Tier, type TierColour } from '../../api/clients'
import { ApiError } from '../../api/http'
import { toneVars } from '../../lib/clients'
import TierChip from './TierChip.vue'

/**
 * The tier list: each tier's name and colour, renamed in place (the rename follows it into policies, rules and picks),
 * a new one added, an unused one removed.
 */
const props = defineProps<{ tiers: Tier[] }>()
const emit = defineEmits<{ changed: [] }>()
const { t } = useI18n()

const errors = ref<Record<string, string>>({})
const newName = ref('')
const newColour = ref<TierColour>('violet')

async function run(key: string, work: () => Promise<unknown>) {
  errors.value = { ...errors.value, [key]: '' }
  try {
    await work()
    emit('changed')
  } catch (e) {
    const first = e instanceof ApiError ? Object.values(e.fieldErrors)[0]?.[0] : undefined
    errors.value = { ...errors.value, [key]: first ?? (e instanceof ApiError && e.status === 409 ? t('clients.tiers.inUse') : t('clients.failed')) }
  }
}

function rename(tier: Tier, event: Event) {
  const name = (event.target as HTMLInputElement).value.trim()
  if (name && name !== tier.name) void run(tier.id, () => clientsApi.updateTier(tier.id, { name }))
}
const recolour = (tier: Tier, colour: TierColour) => colour !== tier.colour && run(tier.id, () => clientsApi.updateTier(tier.id, { colour }))
const remove = (tier: Tier) => run(tier.id, () => clientsApi.removeTier(tier.id))
async function add() {
  await run('new', () => clientsApi.addTier(newName.value, newColour.value))
  if (!errors.value.new) newName.value = ''
}
const usedBy = (tier: Tier) => t('clients.tiers.usedBy', { picks: tier.picks, rules: tier.rules, policies: tier.policies, crm: tier.crm })
</script>

<template>
  <section class="card tier-list" :aria-label="t('clients.tiers.title')">
    <p class="ch">{{ t('clients.tiers.title') }}</p>
    <p class="s intro">{{ t('clients.tiers.intro') }}</p>
    <div v-for="tier in props.tiers" :key="tier.id" class="tl-row">
      <TierChip :tiers="props.tiers" :name="tier.name" />
      <input class="tl-name" :value="tier.name" :aria-label="t('clients.tiers.rename', { tier: tier.name })" maxlength="100" @change="rename(tier, $event)" @keydown.enter.prevent="($event.target as HTMLInputElement).blur()" />
      <span class="swatches" role="radiogroup" :aria-label="t('clients.tiers.colour', { tier: tier.name })">
        <button
          v-for="c in tierColours" :key="c" type="button" role="radio" class="sw" :class="{ on: c === tier.colour }" :style="toneVars(c)"
          :aria-checked="c === tier.colour" :aria-label="t(`clients.colours.${c}`)" :title="t(`clients.colours.${c}`)" @click="recolour(tier, c)"
        ></button>
      </span>
      <span class="s used">{{ tier.inUse ? usedBy(tier) : t('clients.tiers.unused') }}</span>
      <button class="link" type="button" :disabled="tier.inUse" :title="tier.inUse ? t('clients.tiers.inUse') : ''" @click="remove(tier)">{{ t('clients.tiers.remove') }}</button>
      <small v-if="errors[tier.id]" class="error">{{ errors[tier.id] }}</small>
    </div>
    <form class="tl-row add" @submit.prevent="add">
      <input v-model="newName" class="tl-name" required maxlength="100" :placeholder="t('clients.tiers.newPlaceholder')" :aria-label="t('clients.tiers.newName')" />
      <span class="swatches" role="radiogroup" :aria-label="t('clients.tiers.newColour')">
        <button
          v-for="c in tierColours" :key="c" type="button" role="radio" class="sw" :class="{ on: c === newColour }" :style="toneVars(c)"
          :aria-checked="c === newColour" :aria-label="t(`clients.colours.${c}`)" :title="t(`clients.colours.${c}`)" @click="newColour = c"
        ></button>
      </span>
      <button class="btn sm" type="submit">{{ t('clients.tiers.add') }}</button>
      <small v-if="errors.new" class="error">{{ errors.new }}</small>
    </form>
  </section>
</template>

<style scoped>
.tier-list { display: flex; flex-direction: column; gap: 4px; }
.intro { margin: 0 0 8px; }
.tl-row { display: flex; flex-wrap: wrap; align-items: center; gap: 8px 12px; padding-block: 8px; border-block-start: 1px solid var(--line-soft); }
.tl-name { block-size: 32px; inline-size: 180px; max-inline-size: 100%; border: 1px solid var(--line-2); border-radius: 6px; padding-inline: 8px; font: inherit; font-size: 13px; background: var(--surface); color: var(--ink); }
.swatches { display: inline-flex; gap: 4px; }
.sw { inline-size: 20px; block-size: 20px; border-radius: 999px; border: 2px solid var(--surface); outline: 1px solid var(--line-2); background: var(--t-dot); cursor: pointer; padding: 0; }
.sw.on { outline: 2px solid var(--ink); }
.used { flex: 1 1 160px; }
.tl-row .link { margin: 0; }
.tl-row .link:disabled { color: var(--faint); cursor: default; }
.add { border-block-start-style: dashed; }
.error { flex-basis: 100%; }
</style>
