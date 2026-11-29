<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { hm, instantAt, parseHm } from '../../lib/dragPlan'
import type { CalendarItem } from '../../lib/planCalendar'
import { minutesFrom } from '../../lib/time'

/**
 * The same change as a drag, without a mouse: a start time and a length for the block or constant whose panel is
 * open. A task's block is pinned there ("Pin here"; "Unpin" hands it back to Kept). A constant changes on this day
 * or every day. The page does the saving (composables/usePlanEdits), so the toast and Undo are the same as a drag's.
 */
const props = defineProps<{ item: CalendarItem; dayStart: string; now: string | null }>()
const emit = defineEmits<{ save: [start: string, end: string, scope: 'day' | 'everyDay']; unpin: [] }>()
const { t } = useI18n()

const block = computed(() => (props.item.source.type === 'block' ? props.item.source.block : null))
const constant = computed(() => (props.item.source.type === 'constant' ? props.item.source.constant : null))
const max = computed(() => (constant.value ? 8 * 60 : 12 * 60))

const start = ref('')
const minutes = ref(0)
const scope = ref<'day' | 'everyDay'>('day')
watch(() => [props.item.start, props.item.end], () => {
  start.value = hm(minutesFrom(props.dayStart, props.item.start))
  minutes.value = minutesFrom(props.item.start, props.item.end)
}, { immediate: true })

const started = computed(() => !!block.value && Date.parse(block.value.start) < Date.parse(props.now ?? new Date().toISOString()))
const startMinutes = computed(() => parseHm(start.value))
const valid = computed(() => startMinutes.value !== null && Number.isFinite(minutes.value) && minutes.value >= 5 && minutes.value <= max.value)
const changed = computed(() => startMinutes.value !== minutesFrom(props.dayStart, props.item.start) || minutes.value !== minutesFrom(props.item.start, props.item.end))
const id = `te-${Math.random().toString(36).slice(2, 8)}`
const valueOf = (e: Event) => (e.target as HTMLInputElement).value

function save() {
  if (!valid.value) return
  const from = instantAt(props.dayStart, startMinutes.value!)
  emit('save', from, instantAt(props.dayStart, startMinutes.value! + minutes.value), scope.value)
}
</script>

<template>
  <form class="time-edit" :aria-label="t('planEdit.panelLabel')" @submit.prevent="save">
    <p v-if="started" class="s">{{ t('planEdit.started') }}</p>
    <template v-else>
      <div class="fields">
        <label class="field" :for="`${id}-start`">{{ t('planEdit.start') }}
          <input :id="`${id}-start`" :value="start" type="time" step="900" required dir="ltr" @input="start = valueOf($event)" />
        </label>
        <label class="field" :for="`${id}-len`">{{ t('planEdit.length', { unit: t('planEdit.minutes') }) }}
          <input :id="`${id}-len`" :value="minutes" type="number" min="5" :max="max" step="15" inputmode="numeric" required dir="ltr" @input="minutes = Number(valueOf($event))" />
        </label>
      </div>
      <fieldset v-if="constant" class="scope">
        <legend class="sr-only">{{ t('planEdit.scope') }}</legend>
        <label><input type="radio" :name="`${id}-scope`" value="day" :checked="scope === 'day'" @change="scope = 'day'" /> {{ t('planEdit.thisDay') }}</label>
        <label><input type="radio" :name="`${id}-scope`" value="everyDay" :checked="scope === 'everyDay'" @change="scope = 'everyDay'" /> {{ t('planEdit.everyDayChoice') }}</label>
      </fieldset>
      <div class="chips actions">
        <button class="btn sm pri" type="submit" :disabled="!valid || (!changed && (!!constant ? scope === 'day' : !!block?.pinned))">
          {{ block ? t('planEdit.pinHere') : t('planEdit.save') }}
        </button>
        <button v-if="block?.pinned" class="btn sm" type="button" @click="emit('unpin')">{{ t('planEdit.unpin') }}</button>
      </div>
      <p class="s">{{ block ? (block.pinned ? t('planEdit.pinnedNote') : t('planEdit.pinHint')) : constant?.moved ? t('planEdit.movedNote') : t('planEdit.constantHint') }}</p>
    </template>
  </form>
</template>

<style scoped>
.time-edit { display: flex; flex-direction: column; gap: 10px; margin: 0; }
.time-edit p { margin: 0; }
.fields { display: flex; flex-wrap: wrap; gap: 12px; }
.fields .field { flex: 0 1 140px; }
.scope { border: 0; padding: 0; margin: 0; display: flex; gap: 16px; font-size: 13px; }
.actions { gap: 8px; }
</style>
