<script setup lang="ts">
import { nextTick, onBeforeUnmount, ref, useId, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import type { IconName } from '../Icon.vue'
import { brandStyle } from '../../lib/gallery'
import ProviderIcon from './ProviderIcon.vue'

/**
 * The detail panel of a gallery tile: a dialog at the inline end (right in English, left in Hebrew), full width on a
 * phone. Escape, the backdrop and the close button close it; focus moves into it on open and back to the tile on close.
 */
const props = defineProps<{ open: boolean; title: string; subtitle?: string | null; icon: IconName; provider: string; chip?: { cls: string; label: string } | null }>()
const emit = defineEmits<{ close: [] }>()
const { t } = useI18n()

const closeButton = ref<HTMLButtonElement | null>(null)
let opener: HTMLElement | null = null
const id = `drawer-${useId()}`

watch(
  () => props.open,
  async (open) => {
    if (typeof document === 'undefined') return
    if (open) {
      opener = document.activeElement instanceof HTMLElement ? document.activeElement : null
      await nextTick()
      closeButton.value?.focus()
    } else {
      opener?.focus()
      opener = null
    }
  },
)
onBeforeUnmount(() => opener?.focus())
</script>

<template>
  <div v-if="open" class="wrap">
    <div class="backdrop" @click="emit('close')"></div>
    <aside class="drawer" role="dialog" aria-modal="true" :aria-labelledby="id" :style="brandStyle(provider)" @keydown.esc.stop="emit('close')">
      <header class="head">
        <ProviderIcon :icon="icon" :provider="provider" size="lg" />
        <div class="head-text">
          <h2 :id="id" class="title">{{ title }}</h2>
          <div v-if="subtitle" class="s">{{ subtitle }}</div>
        </div>
        <span v-if="chip" class="chip" :class="chip.cls">{{ chip.label }}</span>
        <button ref="closeButton" class="btn sm close" type="button" :aria-label="t('gallery.close')" :title="t('gallery.close')" @click="emit('close')">✕</button>
      </header>
      <div class="body"><slot /></div>
    </aside>
  </div>
</template>

<style scoped>
.wrap { position: fixed; inset: 0; z-index: 50; }
.backdrop { position: absolute; inset: 0; background: rgb(24 24 27 / 0.32); }
.drawer {
  position: absolute; inset-block: 0; inset-inline-end: 0; inline-size: min(480px, 100%); box-sizing: border-box;
  background: var(--bg); border-inline-start: 4px solid var(--brand); box-shadow: 0 0 32px rgb(0 0 0 / 0.18);
  display: flex; flex-direction: column; overflow: hidden;
}
.head { display: flex; align-items: center; gap: 12px; padding: 16px; background: linear-gradient(to bottom, var(--brand-bg), var(--bg)); border-block-end: 1px solid var(--line); }
.head-text { flex: 1 1 auto; min-inline-size: 0; }
.title { margin: 0; font-size: 17px; font-weight: 700; }
.close { flex: none; }
.body { flex: 1 1 auto; overflow-y: auto; padding: 16px; display: flex; flex-direction: column; gap: 16px; }
@media (max-width: 720px) {
  .drawer { inline-size: 100%; border-inline-start: 0; border-block-start: 4px solid var(--brand); }
}
</style>
