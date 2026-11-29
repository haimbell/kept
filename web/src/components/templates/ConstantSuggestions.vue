<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import type { ConstantTemplate } from '../../api/templates'
import { formatMinutes } from '../../lib/time'

/**
 * One-tap constant suggestions: "Lunch · 45 min · 12:00–14:00 · Add". Kept only offers them; adding one makes it
 * the person's own, like any constant they make. added: names the person already keeps (any case).
 */
const props = defineProps<{ title?: string; suggestions: ConstantTemplate[]; added: string[]; busyKey: string | null }>()
const emit = defineEmits<{ add: [key: string] }>()
const { t, locale } = useI18n()

const isAdded = (c: ConstantTemplate) => props.added.some((n) => n.toLocaleLowerCase() === c.name.toLocaleLowerCase())
const when = (c: ConstantTemplate) => (c.windowStart && c.windowEnd ? `${c.windowStart}–${c.windowEnd}` : t('templates.constants.anyTime'))
</script>

<template>
  <div class="sugg" :aria-label="title || t('templates.constants.title')" role="group">
    <p v-if="title" class="s ttl">{{ title }}</p>
    <ul class="row">
      <li v-for="c in suggestions" :key="c.key" class="pill" :data-key="c.key" :class="{ done: isAdded(c) }">
        <span><b>{{ c.name }}</b> · {{ formatMinutes(c.durationMinutes, locale) }} · <span dir="ltr">{{ when(c) }}</span></span>
        <span v-if="isAdded(c)" class="tag">{{ t('templates.constants.added') }}</span>
        <button v-else class="add" type="button" :disabled="busyKey !== null" @click="emit('add', c.key)">{{ t('templates.constants.add') }}</button>
      </li>
    </ul>
  </div>
</template>

<style scoped>
.sugg { display: flex; flex-direction: column; gap: 8px; }
.ttl { margin: 0; font-weight: 600; }
.row { display: flex; flex-wrap: wrap; gap: 8px; margin: 0; padding: 0; list-style: none; }
.pill {
  display: inline-flex; align-items: center; gap: 10px; padding-block: 6px; padding-inline: 12px 6px; border-radius: 999px;
  background: var(--constant-bg); border: 1px dashed var(--constant-line); color: var(--constant-ink); font-size: 13px;
}
.pill.done { border-style: solid; opacity: 0.75; }
.add { block-size: 26px; padding-inline: 10px; border-radius: 999px; border: 0; background: var(--constant-line); color: #fff; font: inherit; font-size: 12px; font-weight: 600; cursor: pointer; }
.add:disabled { opacity: 0.6; cursor: default; }
.tag { font-size: 12px; font-weight: 600; padding-inline-end: 6px; }
</style>
