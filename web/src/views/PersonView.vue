<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import PagePlaceholder from '../components/PagePlaceholder.vue'

// Placeholder: the owning slice replaces this file with the real screen (see NOTES-foundation.md).
defineProps<{ userId: string }>()
const { t } = useI18n()
</script>

<template>
  <PagePlaceholder :title="t('person.title')" />
</template>
