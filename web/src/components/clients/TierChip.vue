<script setup lang="ts">
import { computed } from 'vue'
import type { Tier } from '../../api/clients'
import { tierTone, toneVars } from '../../lib/clients'

/** A tier name in its colour (Key in the accent, Standard blue, Other neutral, custom tiers their own). */
const props = defineProps<{ tiers: Pick<Tier, 'name' | 'colour'>[]; name: string }>()
const tone = computed(() => tierTone(props.tiers, props.name))
</script>

<template>
  <span class="chip tier-chip" :data-tone="tone" :style="toneVars(tone)">{{ name }}</span>
</template>

<style scoped>
.tier-chip { background: var(--t-bg); color: var(--t-ink); font-weight: 600; }
</style>
