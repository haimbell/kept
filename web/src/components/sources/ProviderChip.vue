<script setup lang="ts">
import { computed } from 'vue'
import type { SourceChip } from '../../api/incoming'
import { useProviders } from '../../composables/useProviders'
import { isSampleUrl } from '../../lib/sample'
import SampleBadge from '../sample/SampleBadge.vue'
import ProviderIcon from './ProviderIcon.vue'

/** Where something came from, as the design's .sr chip: the provider's mark and name, linking out to the item itself. */
const props = defineProps<{ chip: Pick<SourceChip, 'provider' | 'title' | 'url' | 'account'> }>()
const providers = useProviders()
// "Gmail · Personal" when the person has several Google accounts.
const name = computed(() => (props.chip.account ? `${providers.name(props.chip.provider)} · ${props.chip.account}` : providers.name(props.chip.provider)))
// The title is outside text: shown as a tooltip, as data.
const tip = computed(() => (props.chip.title ? `${name.value} · ${props.chip.title}` : name.value))
</script>

<template>
  <span v-if="isSampleUrl(chip.url)" class="sr" :title="tip"><ProviderIcon :provider="chip.provider" :icon="providers.icon(chip.provider)" size="xs" />{{ name }} <SampleBadge /></span>
  <a v-else-if="chip.url" class="sr" :href="chip.url" target="_blank" rel="noopener noreferrer" :title="tip" @click.stop><ProviderIcon :provider="chip.provider" :icon="providers.icon(chip.provider)" size="xs" />{{ name }}</a>
  <span v-else class="sr" :title="tip"><ProviderIcon :provider="chip.provider" :icon="providers.icon(chip.provider)" size="xs" />{{ name }}</span>
</template>
