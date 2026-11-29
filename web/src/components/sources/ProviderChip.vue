<script setup lang="ts">
import { computed } from 'vue'
import type { SourceChip } from '../../api/incoming'
import { useProviders } from '../../composables/useProviders'
import Icon from '../Icon.vue'

/** Where something came from, as the design's .sr chip: the provider's icon and name, linking out to the item itself. */
const props = defineProps<{ chip: Pick<SourceChip, 'provider' | 'title' | 'url'> }>()
const providers = useProviders()
const name = computed(() => providers.name(props.chip.provider))
// The title is outside text: shown as a tooltip, as data.
const tip = computed(() => (props.chip.title ? `${name.value} · ${props.chip.title}` : name.value))
</script>

<template>
  <a v-if="chip.url" class="sr" :href="chip.url" target="_blank" rel="noopener noreferrer" :title="tip" @click.stop><Icon :name="providers.icon(chip.provider)" :stroke="2" />{{ name }}</a>
  <span v-else class="sr" :title="tip"><Icon :name="providers.icon(chip.provider)" :stroke="2" />{{ name }}</span>
</template>
