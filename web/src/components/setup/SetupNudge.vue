<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { CurrentUser } from '../../api/auth'
import { resumeStep, setupUnfinished } from '../../lib/setupWizard'

/** On Today while the setup wizard is unfinished (the person chose "Finish later"): one line and the way back. */
const props = defineProps<{ user: CurrentUser | null }>()
const { t } = useI18n()
const show = computed(() => setupUnfinished(props.user))
const step = computed(() => resumeStep(props.user))
</script>

<template>
  <div v-if="show" class="nudge" role="note">
    <div class="txt">
      <div class="t">{{ t('setup.wizard.today.title') }}</div>
      <div class="s">{{ t('setup.wizard.today.text') }}</div>
    </div>
    <RouterLink class="btn pri sm" :to="{ name: 'setup-step', params: { step } }">{{ t('setup.wizard.today.link') }}</RouterLink>
  </div>
</template>

<style scoped>
.nudge { display: flex; flex-wrap: wrap; align-items: center; gap: 12px; padding-block: 12px; padding-inline: 16px; margin-block-end: 16px; border-radius: var(--radius); background: var(--deadline-bg); border-inline-start: 4px solid var(--accent); }
.txt { flex: 1 1 240px; min-inline-size: 0; }
.txt .s { color: var(--due-ink); }
</style>
