<script setup lang="ts">
import { onBeforeUnmount, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import type { PlanToast } from '../../composables/usePlanEdits'

/**
 * The note after a change to the plan ("Lunch moved to 13:30 on Tue · Every day instead? · Undo"), at the bottom of
 * the screen. It goes after a while, but not while the pointer or keyboard focus is on it.
 */
const props = defineProps<{ toast: PlanToast | null }>()
const emit = defineEmits<{ close: [] }>()
const { t } = useI18n()

const LIFETIME_MS = 10_000
const held = ref(false)
let timer: ReturnType<typeof setTimeout> | undefined
function arm() {
  clearTimeout(timer)
  if (props.toast && !held.value) timer = setTimeout(() => emit('close'), LIFETIME_MS)
}
watch(() => props.toast, arm, { immediate: true })
watch(held, arm)
onBeforeUnmount(() => clearTimeout(timer))
</script>

<template>
  <div class="plan-toast-host" aria-live="polite">
    <div v-if="toast" class="plan-toast" :class="{ error: toast.error }" :role="toast.error ? 'alert' : 'status'"
      @pointerenter="held = true" @pointerleave="held = false" @focusin="held = true" @focusout="held = false">
      <span class="msg" dir="auto">{{ toast.message }}</span>
      <template v-for="a in toast.actions" :key="a.label">
        <a v-if="a.href" class="link" :href="a.href" target="_blank" rel="noopener noreferrer">{{ a.label }} ↗</a>
        <button v-else class="link" type="button" @click="a.run?.()">{{ a.label }}</button>
      </template>
      <button class="x" type="button" :aria-label="t('task.close')" @click="emit('close')">✕</button>
    </div>
  </div>
</template>

<style scoped>
.plan-toast-host { position: fixed; inset-inline: 0; inset-block-end: 20px; display: flex; justify-content: center; pointer-events: none; z-index: 50; padding-inline: 16px; }
.plan-toast {
  pointer-events: auto; display: flex; flex-wrap: wrap; align-items: baseline; gap: 6px 14px; max-inline-size: 640px; padding: 12px 16px;
  border-radius: var(--radius-sm); background: var(--ink); color: var(--surface); font-size: 14px; box-shadow: 0 8px 24px rgb(0 0 0 / 0.2);
}
.plan-toast.error { background: var(--risk); }
.plan-toast .link { color: inherit; font-weight: 600; text-decoration: underline; margin: 0; }
.plan-toast .x { background: none; border: 0; color: inherit; opacity: 0.7; cursor: pointer; font: inherit; padding: 0 2px; }
.msg { flex: 1 1 200px; }
</style>
