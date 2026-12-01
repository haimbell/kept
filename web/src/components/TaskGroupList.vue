<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import type { Block } from '../api/plan'
import { blockGroupLabel } from '../lib/managerCalendar'
import { formatTime } from '../lib/time'

/**
 * The tasks behind one "N tasks" block (lib/managerCalendar groupBlocks): short tasks back to back, listed with their
 * times so one can be opened. Today's day panel and the Person screen's side panel use it.
 */
const props = defineProps<{ blocks: Block[]; timeZone: string; selectedId?: string | null; hint: string; marked?: string[] }>()
const emit = defineEmits<{ pick: [block: Block]; close: [] }>()
const { t, locale } = useI18n()

const count = (n: number) => t('person.group.count', { n }, n)
const span = (b: Block) => `${formatTime(b.start, props.timeZone, locale.value)}–${formatTime(b.end, props.timeZone, locale.value)}`
</script>

<template>
  <section class="card tgl" :aria-label="t('person.group.title')">
    <div class="tgl-top">
      <p class="ch">{{ blockGroupLabel(blocks, count) }}</p>
      <button class="btn sm" type="button" :aria-label="t('person.priority.close')" @click="emit('close')">✕</button>
    </div>
    <p class="s tgl-hint">{{ hint }}</p>
    <ul class="tgl-list">
      <li v-for="b in blocks" :key="b.task?.id ?? b.start">
        <button class="tgl-item" :class="{ on: !!b.task && selectedId === b.task.id, mine: !!b.task && !!marked?.includes(b.task.id) }" type="button"
          :aria-pressed="!!b.task && selectedId === b.task.id" @click="emit('pick', b)">
          <span class="t" dir="auto">{{ b.task?.title }}</span><span class="s">{{ span(b) }}</span>
        </button>
      </li>
    </ul>
  </section>
</template>

<style scoped>
.tgl-top { display: flex; align-items: center; justify-content: space-between; gap: 8px; }
.tgl-top .ch { margin: 0; }
.tgl-hint { margin: 4px 0 12px; color: var(--faint); }
.tgl-list { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 4px; max-block-size: 360px; overflow-y: auto; }
.tgl-item { all: unset; box-sizing: border-box; display: flex; justify-content: space-between; gap: 8px; inline-size: 100%; padding: 6px 8px; border-radius: var(--radius-sm); cursor: pointer; font-size: 13px; }
.tgl-item:hover, .tgl-item.on { background: var(--line-soft); }
.tgl-item.mine { border-inline-start: 3px solid var(--accent); }
.tgl-item:focus-visible { outline: 2px solid var(--accent); }
.tgl-item .s { flex: none; }
</style>
