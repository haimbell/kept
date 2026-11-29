<script setup lang="ts">
import { useI18n } from 'vue-i18n'

/** "Sample": marks a sample source (and what it brought) wherever it appears. */
const { t } = useI18n()
</script>

<template>
  <span class="chip accent sample-badge" data-sample="true">{{ t('sample.badge') }}</span>
</template>

<style scoped>
.sample-badge { block-size: 18px; padding-inline: 6px; font-size: 11px; font-weight: 600; flex: none; }
</style>
