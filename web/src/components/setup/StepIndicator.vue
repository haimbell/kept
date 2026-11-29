<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { SetupStep } from '../../api/setup'

/**
 * The wizard's steps (design: Setup .steps), in colour: done steps are green with a tick, the current one is the
 * accent, the rest are quiet. The account is always step one and always done once the wizard shows.
 */
const props = defineProps<{ steps: ('account' | SetupStep)[]; current: 'account' | SetupStep; member?: boolean }>()
const { t } = useI18n()

const at = computed(() => props.steps.indexOf(props.current))
const label = (s: 'account' | SetupStep) => t(`setup.wizard.steps.${s === 'week' && props.member ? 'weekMember' : s}`)
</script>

<template>
  <ol class="steps" :aria-label="t('setup.wizard.progress')">
    <li v-for="(s, i) in steps" :key="s" class="st" :class="{ done: i < at, on: i === at }" :data-step="s" :aria-current="i === at ? 'step' : undefined">
      <span v-if="i > 0" class="ln" aria-hidden="true"></span>
      <i aria-hidden="true">{{ i < at ? '✓' : i + 1 }}</i>
      <span class="nm">{{ label(s) }}</span>
    </li>
  </ol>
</template>

<style scoped>
.steps { list-style: none; margin: 0 0 24px; padding: 0; display: flex; flex-wrap: wrap; gap: 8px; align-items: center; justify-content: center; font-size: 13px; color: var(--muted); }
.st { display: flex; align-items: center; gap: 8px; }
.st i { font-style: normal; inline-size: 24px; block-size: 24px; border-radius: 50%; display: inline-flex; align-items: center; justify-content: center; font-size: 12px; font-weight: 600; background: var(--line-soft); color: var(--muted); flex: none; }
.st.done i { background: var(--constant-line); color: #fff; }
.st.done .nm { color: var(--constant-ink); }
.st.on { color: var(--ink); font-weight: 600; }
.st.on i { background: var(--accent); color: #fff; box-shadow: 0 0 0 4px var(--focus); }
.ln { inline-size: 24px; block-size: 2px; border-radius: 1px; background: var(--line-2); }
.st.done .ln, .st.on .ln { background: var(--constant-line); }
@media (max-width: 640px) {
  .st:not(.on) .nm { display: none; }
}
</style>
