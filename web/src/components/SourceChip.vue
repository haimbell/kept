<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { Source } from '../api/plan'
import { sourceLabel } from '../lib/planCalendar'
import Icon, { type IconName } from './Icon.vue'

/** A task's source as the design's .sr chip: "From Dana", "Email", "Jira FIN-230". Links out when there is a URL. */
const props = defineProps<{ source: Source }>()
const { t } = useI18n()

const label = computed(() => {
  const { key, values } = sourceLabel(props.source)
  return t(key, values)
})
const icon = computed<IconName>(() => {
  switch (props.source.kind) {
    case 'person': return 'person'
    case 'email': return 'email'
    case 'webhook': return 'webhook'
    case 'slack': return 'chat'
    case 'recurring': return 'recurring'
    case 'calendar': return 'calendar'
    default: return 'link'
  }
})
</script>

<template>
  <a v-if="source.url" class="sr" :href="source.url" target="_blank" rel="noopener noreferrer" @click.stop><Icon :name="icon" :stroke="2" />{{ label }}</a>
  <span v-else class="sr"><Icon :name="icon" :stroke="2" />{{ label }}</span>
</template>
