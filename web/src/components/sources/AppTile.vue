<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { IconName } from '../Icon.vue'
import { brandStyle, tileChip, type Tile } from '../../lib/gallery'
import ProviderIcon from './ProviderIcon.vue'

/**
 * One app or source in the Connections gallery: its brand-tinted icon, name, how many instances it has ("2 inboxes")
 * or what it is, and a coloured state chip. A button: it opens the app's drawer.
 */
const props = defineProps<{ tile: Tile; name: string; icon: IconName; summary?: string | null; selected?: boolean; stateLabel?: string | null }>()
const emit = defineEmits<{ open: [] }>()
const { t } = useI18n()

const chip = computed(() => tileChip(props.tile.state))
const label = computed(() => props.stateLabel ?? t(chip.value.key))
const countLabel = computed(() => (props.tile.count > 0 ? t(`gallery.count.${props.tile.countKey}`, props.tile.count) : null))
const sub = computed(() => countLabel.value ?? props.summary ?? '')
</script>

<template>
  <button type="button" class="tile" :class="tile.state" :data-key="tile.key" :data-state="tile.state" :data-count="tile.count" :style="brandStyle(tile.provider)"
    aria-haspopup="dialog" :aria-expanded="selected ? 'true' : 'false'" :aria-label="t('gallery.open', { name: countLabel ? `${name} · ${countLabel}` : name, state: label })"
    @click="emit('open')">
    <ProviderIcon :icon="icon" :provider="tile.provider" size="lg" />
    <span class="body">
      <span class="t">{{ name }}<template v-if="countLabel"> <span class="dot">·</span> <span class="n">{{ tile.count }}</span></template></span>
      <span v-if="sub" class="s">{{ sub }}</span>
    </span>
    <span class="chip" :class="chip.cls">{{ label }}</span>
  </button>
</template>

<style scoped>
.tile {
  display: flex; align-items: center; gap: 12px; padding: 14px; min-inline-size: 0; inline-size: 100%; box-sizing: border-box;
  border: 1px solid var(--line); border-inline-start: 4px solid var(--brand); border-radius: var(--radius);
  background: linear-gradient(to bottom, var(--brand-bg), var(--surface) 70%); color: var(--ink); font: inherit; text-align: start; cursor: pointer;
  transition: box-shadow 0.15s, transform 0.15s;
}
.tile:hover { box-shadow: 0 2px 10px color-mix(in srgb, var(--brand) 18%, transparent); transform: translateY(-1px); }
.tile[aria-expanded='true'] { box-shadow: 0 0 0 3px var(--focus); }
.tile.error { border-color: color-mix(in srgb, var(--error) 45%, var(--line)); border-inline-start-color: var(--error); }
.tile.notConnected { background: var(--surface); }
.body { display: flex; flex-direction: column; gap: 2px; min-inline-size: 0; flex: 1 1 auto; }
.body .t, .body .s { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.dot { color: var(--faint); font-weight: 400; }
.n { color: var(--brand); }
.chip { flex: none; }
.chip.warn { background: color-mix(in srgb, var(--error) 12%, var(--surface)); color: var(--error); }
@media (prefers-reduced-motion: reduce) { .tile { transition: none; } .tile:hover { transform: none; } }
</style>
