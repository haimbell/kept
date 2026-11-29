<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import type { Tier } from '../../api/clients'
import { toneVars } from '../../lib/clients'

/**
 * The tier picker (design: .seg): one coloured segment per tier, the chosen one filled in its colour, the others
 * showing a dot of theirs. Picking the chosen one again does nothing; clearing is the row's own action.
 */
const props = withDefaults(defineProps<{ tiers: Pick<Tier, 'name' | 'colour'>[]; value: string | null; label: string; disabled?: boolean }>(), { disabled: false })
const emit = defineEmits<{ pick: [tier: string] }>()
const { t } = useI18n()

const isOn = (name: string) => !!props.value && props.value.toLowerCase() === name.toLowerCase()
</script>

<template>
  <div class="seg tiers" role="radiogroup" :aria-label="label">
    <button
      v-for="tier in tiers"
      :key="tier.name"
      type="button"
      role="radio"
      class="tier"
      :class="{ on: isOn(tier.name) }"
      :data-tone="tier.colour"
      :style="toneVars(tier.colour)"
      :aria-checked="isOn(tier.name)"
      :disabled="disabled"
      :title="t('clients.setTo', { tier: tier.name })"
      @click="!isOn(tier.name) && emit('pick', tier.name)"
    >
      <span class="dot" aria-hidden="true"></span>{{ tier.name }}
    </button>
  </div>
</template>

<style scoped>
.tiers { flex-wrap: wrap; }
.seg .tier { block-size: 28px; padding-inline: 10px; gap: 6px; font-size: 12.5px; border-inline-start: 1px solid var(--line); }
.seg .tier:first-child { border-inline-start: 0; }
.seg .tier:hover:not(.on):not(:disabled) { background: var(--hover); }
.seg .tier.on { background: var(--t-bg); color: var(--t-ink); font-weight: 600; }
.dot { inline-size: 8px; block-size: 8px; border-radius: 999px; background: var(--t-dot); flex: none; }
.tier.on .dot { background: currentColor; }
.seg .tier:disabled { cursor: default; opacity: 0.6; }
</style>
