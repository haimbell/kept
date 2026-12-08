<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import { liveStatus } from '../lib/live'

/** By the date on Today: a small dot that breathes while Kept is live (changes appear by themselves), grey while it reconnects. */
const { t } = useI18n()
</script>

<template>
  <span class="live-dot" :class="liveStatus" role="status" :title="t(`live.${liveStatus}`)" :aria-label="t(`live.${liveStatus}`)">
    <span class="dot" aria-hidden="true"></span><span class="label">{{ t('live.label') }}</span>
  </span>
</template>

<style scoped>
.live-dot { display: inline-flex; align-items: center; gap: 6px; font-size: 12px; color: var(--ink-2); white-space: nowrap; }
.dot { position: relative; inline-size: 8px; block-size: 8px; border-radius: 50%; background: var(--faint); }
.live .dot { background: var(--ok, #12b76a); }
.live .dot::after { content: ''; position: absolute; inset: 0; border-radius: 50%; background: inherit; animation: breathe 2.4s ease-out infinite; }
.connecting .label, .offline .label { color: var(--faint); }
@keyframes breathe { from { transform: scale(1); opacity: 0.6; } to { transform: scale(2.6); opacity: 0; } }
@media (prefers-reduced-motion: reduce) { .live .dot::after { animation: none; } }
@media (max-width: 720px) { .label { display: none; } }
</style>
