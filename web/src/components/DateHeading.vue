<script setup lang="ts">
import { ref } from 'vue'
import { useI18n } from 'vue-i18n'

/**
 * A heading that is also the date picker ("Today · Tuesday, December 1 ▾"): it already says which day or week is
 * shown, so a click on it opens the browser's date picker and emits the date picked. Used by Today (Day and Week) and
 * the Person calendar.
 */
const props = withDefaults(defineProps<{ text: string; value: string; level?: 1 | 2 }>(), { level: 1 })
const emit = defineEmits<{ pick: [date: string] }>()
const { t } = useI18n()

const input = ref<HTMLInputElement | null>(null)
function open() {
  const el = input.value
  if (!el) return
  try {
    el.showPicker()
  } catch {
    // No showPicker (older browsers): the field takes focus and opens with the keyboard.
    el.focus()
  }
}
</script>

<template>
  <component :is="props.level === 1 ? 'h1' : 'h2'" class="dh-h">
    <button class="dh-pick" type="button" :aria-label="t('common.pickDate', { current: text })" @click="open">
      {{ text }}<span class="dh-caret" aria-hidden="true">▾</span>
    </button>
    <input ref="input" class="dh-date" type="date" tabindex="-1" aria-hidden="true" :value="value" @change="(e) => (e.target as HTMLInputElement).value && emit('pick', (e.target as HTMLInputElement).value)" />
  </component>
</template>

<style scoped>
.dh-h { position: relative; margin: 0; }
.dh-pick { all: unset; cursor: pointer; display: inline-flex; align-items: center; gap: 6px; border-radius: var(--radius-sm); padding: 2px 6px; margin-inline-start: -6px; }
.dh-pick:hover { background: var(--line-soft); }
.dh-pick:focus-visible { outline: 2px solid var(--accent); }
.dh-caret { font-size: 0.6em; color: var(--muted); }
/* The picker opens from the heading; the field itself stays out of sight under it. */
.dh-date { position: absolute; inset-inline-start: 0; inset-block-end: 0; inline-size: 1px; block-size: 1px; opacity: 0; pointer-events: none; border: 0; padding: 0; }
</style>
