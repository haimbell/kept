<script setup lang="ts">
import { computed } from 'vue'
import Icon, { type IconName } from '../Icon.vue'
import { brandOf, genericOf, tintOf } from './brands'

/**
 * The design's .lg square: a source's icon on a soft tile. Give a provider or app key ('slack', 'gmail',
 * 'google-calendar', 'github', 'atlassian'…) for its brand mark; a key without one falls back to `icon`, then to a
 * link, as a tinted line icon. Sizes: xs is the bare 12px mark for .sr chips, sm 28px, md 36px, lg 48px for galleries.
 */
const props = withDefaults(defineProps<{ provider?: string | null; icon?: IconName; size?: 'xs' | 'sm' | 'md' | 'lg' }>(), {
  provider: null,
  icon: undefined,
  size: 'md',
})

const brand = computed(() => brandOf(props.provider))
const fallback = computed<IconName>(() => props.icon ?? genericOf(props.provider) ?? 'link')
const style = computed(() => {
  if (brand.value) return { '--tile': brand.value.tile }
  const tint = tintOf(fallback.value)
  return { '--tile': tint.tile, '--mark': tint.color }
})
</script>

<template>
  <span class="pi" :class="size" :style="style" :data-brand="brand?.key" :data-icon="brand ? undefined : fallback" aria-hidden="true">
    <svg v-if="brand" viewBox="0 0 24 24"><path v-for="(p, i) in brand.paths" :key="i" :d="p.d" :fill="p.fill"></path></svg>
    <Icon v-else :name="fallback" :stroke="size === 'xs' ? 2 : undefined" />
  </span>
</template>

<style scoped>
.pi {
  inline-size: 36px; block-size: 36px; border-radius: var(--radius-sm); background: var(--tile, var(--line-soft)); color: var(--mark, var(--ink-2));
  display: flex; align-items: center; justify-content: center; flex: none; box-shadow: inset 0 0 0 1px rgba(24, 24, 27, 0.07);
}
.pi :deep(svg) { inline-size: 18px; block-size: 18px; }
.pi.sm { inline-size: 28px; block-size: 28px; border-radius: 6px; }
.pi.sm :deep(svg) { inline-size: 15px; block-size: 15px; }
.pi.lg { inline-size: 48px; block-size: 48px; border-radius: var(--radius); }
.pi.lg :deep(svg) { inline-size: 26px; block-size: 26px; }
/* Inside a chip: just the mark, in its colour, no tile. */
.pi.xs { display: inline-flex; inline-size: auto; block-size: auto; background: none; box-shadow: none; border-radius: 0; }
.pi.xs :deep(svg) { inline-size: 12px; block-size: 12px; }
</style>
