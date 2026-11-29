<script setup lang="ts">
import Icon, { type IconName } from '../Icon.vue'

/**
 * The design's .lg square: a provider's icon on a soft tile. `provider` ("slack", "gmail") names the app for its
 * brand mark; until brand marks land it is accepted and the line icon is drawn.
 */
defineProps<{ icon: IconName; provider?: string | null; size?: 'sm' | 'lg' }>()
</script>

<template>
  <span class="lg" :class="size === 'lg' ? 'large' : size" :data-provider="provider ?? undefined" aria-hidden="true"><Icon :name="icon" /></span>
</template>

<style scoped>
.lg { inline-size: 36px; block-size: 36px; border-radius: var(--radius-sm); background: var(--brand-bg, var(--line-soft)); display: flex; align-items: center; justify-content: center; color: var(--brand, var(--ink-2)); flex: none; }
.lg :deep(svg) { inline-size: 18px; block-size: 18px; }
.lg.sm { inline-size: 28px; block-size: 28px; border-radius: 6px; }
.lg.sm :deep(svg) { inline-size: 15px; block-size: 15px; }
.lg.large { inline-size: 44px; block-size: 44px; border-radius: 10px; }
.lg.large :deep(svg) { inline-size: 22px; block-size: 22px; }
</style>
