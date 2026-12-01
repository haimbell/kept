<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { DesktopOffer } from '../lib/desktop'

/**
 * The desktop app's installer for this computer (Mac or Windows) and how to install it. The builds aren't signed yet, so
 * the steps include the one-time Open Anyway (macOS) or Run anyway (SmartScreen), then the address to type in the app.
 * Compact (the notification gate): the steps fold under "How to install".
 */
const props = defineProps<{ offer: DesktopOffer; compact?: boolean }>()
const { t, tm, rt } = useI18n()

const address = window.location.origin
const steps = computed(() => (tm(`desktopApp.steps.${props.offer.system}`) as unknown as Parameters<typeof rt>[0][]).map((s) => rt(s, { address })))
</script>

<template>
  <div class="dl">
    <a class="btn" :class="compact ? '' : 'pri'" :href="offer.url" download>{{ t(`desktopApp.download.${offer.system}`) }}</a>
    <details :open="!compact">
      <summary class="s">{{ t('desktopApp.howTo') }}</summary>
      <ol class="steps">
        <li v-for="(s, i) in steps" :key="i">{{ s }}</li>
      </ol>
    </details>
  </div>
</template>

<style scoped>
.dl { display: flex; flex-direction: column; align-items: flex-start; gap: 10px; }
details { inline-size: 100%; }
summary { cursor: pointer; }
.steps { margin: 8px 0 0; padding-inline-start: 22px; display: flex; flex-direction: column; gap: 6px; font-size: 14px; color: var(--ink-2); }
</style>
