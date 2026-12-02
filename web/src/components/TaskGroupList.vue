<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { Block } from '../api/plan'
import { blockGroupLabel } from '../lib/managerCalendar'
import { formatTime } from '../lib/time'

/**
 * The tasks behind one "N tasks" block (lib/managerCalendar groupBlocks): short tasks back to back, listed with their
 * times so one can be opened. Today's day panel and the Person screen's side panel use it. It sits beside the calendar
 * like a task's panel and opens like an accordion: the picked task's card (the #open slot) unfolds under its row, and
 * picking the row again folds it.
 */
const props = defineProps<{ blocks: Block[]; timeZone: string; selectedId?: string | null; hint: string; marked?: string[] }>()
const emit = defineEmits<{ pick: [block: Block]; close: [] }>()
const { t, locale } = useI18n()

const count = (n: number) => t('person.group.count', { n }, n)
// Tasks named "<what> · <who>" back to back share their <what>: said once (the header says it when all share it),
// and each row shows only its <who>.
const heads = computed(() => props.blocks.map((b) => {
  const title = b.task?.title ?? ''
  const at = title.indexOf(' · ')
  return at > 0 ? { head: title.slice(0, at).trim(), rest: title.slice(at + 3).trim() } : null
}))
const allShare = computed(() => heads.value.every((h) => h && h.head === heads.value[0]?.head))
const shares = (i: number) => {
  const h = heads.value[i]
  return !!h && (heads.value[i - 1]?.head === h.head || heads.value[i + 1]?.head === h.head)
}
const rowTitle = (b: Block, i: number) => (allShare.value || shares(i) ? heads.value[i]!.rest : b.task?.title)
const subhead = (i: number) => (!allShare.value && shares(i) && heads.value[i - 1]?.head !== heads.value[i]!.head ? heads.value[i]!.head : null)

// A task split into several blocks has several rows: only its first one unfolds.
const openIndex = computed(() => (props.selectedId ? props.blocks.findIndex((b) => b.task?.id === props.selectedId) : -1))
const span = (b: Block) => `${formatTime(b.start, props.timeZone, locale.value)}–${formatTime(b.end, props.timeZone, locale.value)}`
</script>

<template>
  <aside class="card panel tgl" :aria-label="t('person.group.title')">
    <div class="tgl-top">
      <p class="ch">{{ blockGroupLabel(blocks, count) }}</p>
      <button class="btn sm" type="button" :aria-label="t('person.priority.close')" @click="emit('close')">✕</button>
    </div>
    <p class="s tgl-hint">{{ hint }}</p>
    <ul class="tgl-list" :class="{ open: !!selectedId }">
      <li v-for="(b, i) in blocks" :key="`${b.task?.id ?? ''}${b.start}`" :class="{ sub: allShare || shares(i) }">
        <p v-if="subhead(i)" class="tgl-head" dir="auto">{{ subhead(i) }}</p>
        <button class="tgl-item" :class="{ on: !!b.task && selectedId === b.task.id, mine: !!b.task && !!marked?.includes(b.task.id) }" type="button"
          :aria-expanded="i === openIndex" @click="emit('pick', b)">
          <span class="t" dir="auto" :title="b.task?.title">{{ rowTitle(b, i) }}</span><span class="s">{{ span(b) }}</span><span class="chev" aria-hidden="true">›</span>
        </button>
        <div v-if="i === openIndex && $slots.open" class="tgl-open"><slot name="open" :block="b" /></div>
      </li>
    </ul>
  </aside>
</template>

<style scoped>
.tgl { flex: 2 1 380px; min-inline-size: 0; box-sizing: border-box; padding: 20px; }
.tgl-top { display: flex; align-items: center; justify-content: space-between; gap: 8px; }
.tgl-top .ch { margin: 0; }
.tgl-hint { margin: 4px 0 12px; color: var(--faint); }
.tgl-list { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 4px; max-block-size: 360px; overflow-y: auto; }
.tgl-item { all: unset; box-sizing: border-box; display: flex; justify-content: space-between; gap: 8px; inline-size: 100%; padding: 6px 8px; border-radius: var(--radius-sm); cursor: pointer; font-size: 13px; }
.tgl-item:hover, .tgl-item.on { background: var(--line-soft); }
.tgl-item.mine { border-inline-start: 3px solid var(--accent); }
.tgl-item:focus-visible { outline: 2px solid var(--accent); }
.tgl-item .s { flex: none; }
.tgl-item .t { flex: 1 1 0; min-inline-size: 0; }
.tgl-item .chev { flex: none; color: var(--muted); transition: transform 0.15s; }
.tgl-item[aria-expanded='true'] .chev { transform: rotate(90deg); }
.tgl-head { margin: 8px 0 2px; padding-inline: 8px; font-size: 12px; font-weight: 600; color: var(--muted); }
.tgl-list > li:first-child > .tgl-head { margin-block-start: 0; }
.tgl-list.open { max-block-size: none; overflow: visible; }
.tgl-open { margin: 4px 0 12px; padding-inline-start: 12px; border-inline-start: 3px solid var(--accent-mid); }
</style>
