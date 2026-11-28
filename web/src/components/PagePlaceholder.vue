<script setup lang="ts">
import { useI18n } from 'vue-i18n'

/** Stands in for a screen a slice hasn't built yet. Replace the view file, not this component. */
defineProps<{ title: string }>()
const { t } = useI18n()
</script>

<template>
  <div class="top"><h1 class="h1">{{ title }}</h1></div>
  <section class="card empty">{{ t('common.notBuilt') }}</section>
</template>
