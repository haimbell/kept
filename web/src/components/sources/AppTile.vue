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
  <button type="button" class="app-tile" :class="tile.state" :data-key="tile.key" :data-state="tile.state" :data-count="tile.count" :style="brandStyle(tile.provider)"
    aria-haspopup="dialog" :aria-expanded="selected ? 'true' : 'false'" :aria-label="t('gallery.open', { name: countLabel ? `${name} · ${countLabel}` : name, state: label })"
    @click="emit('open')">
    <ProviderIcon :icon="icon" :provider="tile.provider" size="lg" />
    <span class="body">
      <span class="t">{{ name }}<template v-if="countLabel"> <span class="dot">·</span> <span class="n">{{ tile.count }}</span></template></span>
      <span v-if="sub" class="s">{{ sub }}</span>
      <span class="chip" :class="chip.cls">{{ label }}</span>
    </span>
  </button>
</template>

<style scoped>
/*
 * Not .tile: that global class is the 36px icon square, and its centring and flex: none leaked in.
 * The state chip sits under the name, so the name gets the full width and wraps rather than truncating.
 * The brand edge is a stripe inside the card's own clip, not a thick rounded border that curves away from it.
 */
.app-tile {
  position: relative; overflow: hidden; display: flex; align-items: flex-start; gap: 12px; padding: 14px; padding-inline-start: 18px;
  min-inline-size: 0; inline-size: 100%; block-size: 100%; box-sizing: border-box;
  border: 1px solid var(--line); border-radius: var(--radius);
  background: linear-gradient(to bottom, var(--brand-bg), var(--surface) 70%); color: var(--ink); font: inherit; text-align: start; cursor: pointer;
  transition: box-shadow 0.15s, transform 0.15s;
}
.app-tile::before { content: ''; position: absolute; inset-block: 0; inset-inline-start: 0; inline-size: 4px; background: var(--brand); }
.app-tile:hover { box-shadow: 0 2px 10px color-mix(in srgb, var(--brand) 18%, transparent); transform: translateY(-1px); }
.app-tile[aria-expanded='true'] { box-shadow: 0 0 0 3px var(--focus); }
.app-tile.error { border-color: color-mix(in srgb, var(--error) 45%, var(--line)); }
.app-tile.error::before { background: var(--error); }
.app-tile.notConnected { background: var(--surface); }
.body { display: flex; flex-direction: column; align-items: flex-start; gap: 4px; min-inline-size: 0; flex: 1 1 auto; }
.body .t { line-height: 1.3; overflow-wrap: anywhere; }
.body .s { overflow: hidden; display: -webkit-box; -webkit-line-clamp: 2; line-clamp: 2; -webkit-box-orient: vertical; }
.dot { margin-inline: 2px; color: var(--faint); font-weight: 400; }
.n { color: var(--brand); }
.chip { margin-block-start: 2px; }
.chip.warn { background: color-mix(in srgb, var(--error) 12%, var(--surface)); color: var(--error); }
@media (prefers-reduced-motion: reduce) { .app-tile { transition: none; } .app-tile:hover { transform: none; } }
</style>
