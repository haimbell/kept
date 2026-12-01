<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import { readHidden, weekFilterKinds, writeHidden, type WeekFilterKind } from '../../lib/personWeekFilter'

/**
 * Person screen: toggles that show or hide their tasks, work you gave, busy, free and off time on the week. The model is
 * the hidden kinds; it starts from what this browser remembers.
 */
const hidden = defineModel<WeekFilterKind[]>({ required: true })
const { t } = useI18n()

const remembered = readHidden()
if (remembered.length) hidden.value = remembered

function toggle(kind: WeekFilterKind) {
  const next = hidden.value.includes(kind) ? hidden.value.filter((k) => k !== kind) : [...hidden.value, kind]
  hidden.value = next
  writeHidden(next)
}
const swatch: Record<WeekFilterKind, string> = { task: 'deadline', fromYou: 'deadline wf-mine', busy: 'internal', free: 'free', off: 'wf-off' }
</script>

<template>
  <div class="seg wf" role="group" :aria-label="t('personFind.filter.label')">
    <button v-for="k in weekFilterKinds" :key="k" type="button" :aria-pressed="!hidden.includes(k)" @click="toggle(k)">
      <span class="sq" :class="swatch[k]"></span>{{ t(`personFind.filter.${k}`) }}
    </button>
  </div>
</template>

<style scoped>
.wf { flex-wrap: wrap; }
.wf button[aria-pressed='false'] { text-decoration: line-through; }
.wf-off { background: repeating-linear-gradient(135deg, var(--off-a) 0 3px, var(--off-b) 3px 6px); border: 1px solid var(--line); }
.wf-mine { box-shadow: inset 3px 0 0 var(--accent); }
:global([dir='rtl']) .wf-mine { box-shadow: inset -3px 0 0 var(--accent); }
</style>
