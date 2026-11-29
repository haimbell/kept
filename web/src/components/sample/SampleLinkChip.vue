<script setup lang="ts">
import { useI18n } from 'vue-i18n'

/**
 * Where a link from a sample source would be ("Open thread", "Open in calendar"): a plain chip, not a button, since a
 * sample link (see lib/sample isSampleUrl) has nothing behind it. `label` names what it stands for, e.g. a recap source.
 */
defineProps<{ label?: string | null }>()
const { t } = useI18n()
</script>

<template>
  <span class="chip sample-link" data-sample-link="true" :title="t('sample.link')">{{ label ? `${label} · ${t('sample.noLink')}` : t('sample.noLink') }}</span>
</template>

<style scoped>
.sample-link { border-style: dashed; }
</style>
