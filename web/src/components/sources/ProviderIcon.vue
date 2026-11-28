<script setup lang="ts">
import Icon, { type IconName } from '../Icon.vue'

/** The design's .lg square: a provider's icon on a soft tile. */
defineProps<{ icon: IconName; size?: 'sm' }>()
</script>

<template>
  <span class="lg" :class="size" aria-hidden="true"><Icon :name="icon" /></span>
</template>

<style scoped>
.lg { inline-size: 36px; block-size: 36px; border-radius: var(--radius-sm); background: var(--line-soft); display: flex; align-items: center; justify-content: center; color: var(--ink-2); flex: none; }
.lg :deep(svg) { inline-size: 18px; block-size: 18px; }
.lg.sm { inline-size: 28px; block-size: 28px; border-radius: 6px; }
.lg.sm :deep(svg) { inline-size: 15px; block-size: 15px; }
</style>
