<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { Source } from '../api/plan'
import { sourceLabel } from '../lib/planCalendar'
import type { IconName } from './Icon.vue'
import { isSampleUrl } from '../lib/sample'
import ProviderIcon from './sources/ProviderIcon.vue'
import SampleBadge from './sample/SampleBadge.vue'

/** A task's source as the design's .sr chip: "From Dana", "Email", "Jira FIN-230", with a brand mark when the kind is a known app. Links out when there is a URL. */
const props = defineProps<{ source: Source }>()
const { t } = useI18n()

// "Email · Personal" when the person has several Google accounts.
const label = computed(() => {
  const { key, values } = sourceLabel(props.source)
  return props.source.account ? `${t(key, values)} · ${props.source.account}` : t(key, values)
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
  <span v-if="isSampleUrl(source.url)" class="sr" :title="t('sample.link')"><ProviderIcon :provider="source.kind" :icon="icon" size="xs" />{{ label }} <SampleBadge /></span>
  <a v-else-if="source.url" class="sr" :href="source.url" target="_blank" rel="noopener noreferrer" @click.stop><ProviderIcon :provider="source.kind" :icon="icon" size="xs" />{{ label }}</a>
  <span v-else class="sr"><ProviderIcon :provider="source.kind" :icon="icon" size="xs" />{{ label }}</span>
</template>
