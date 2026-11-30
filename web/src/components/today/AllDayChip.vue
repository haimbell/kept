<script setup lang="ts">
import { computed, ref, useId } from 'vue'
import { useI18n } from 'vue-i18n'
import { planApi, type CalendarEventView } from '../../api/plan'
import { useMenuButton } from '../../composables/useMenuButton'
import { blocksDay, blocksRequest, type BlocksChoice } from '../../lib/allDay'
import Icon from '../Icon.vue'

/**
 * One all-day event as a chip above the hour grid: its title and whether it blocks the day (a warn chip) or not (a
 * plain one). Only out of office blocks by default; the chip opens a menu to say otherwise, or to go back to the
 * calendar's setting once overridden. Picking one saves it and emits changed, so the page reloads its free time.
 * Keyboard and pointer behave as in TodayMore (composables/useMenuButton).
 */
const props = defineProps<{ event: CalendarEventView; compact?: boolean }>()
const emit = defineEmits<{ changed: [] }>()
const { t } = useI18n()
const { open, button, menu, hide, toggle, onButtonKey, onMenuKey } = useMenuButton()
const id = `allday-${useId()}`
const blocks = computed(() => blocksDay(props.event))
const busy = ref(false)
const failed = ref(false)

async function pick(choice: BlocksChoice) {
  if (busy.value) return
  const send = blocksRequest(props.event, choice)
  if (send === undefined) return hide(true)
  busy.value = true
  failed.value = false
  try {
    await planApi.setEventBlocks(props.event.id, send)
    hide(true)
    emit('changed')
  } catch {
    failed.value = true
    hide(true)
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div class="ad" :class="{ compact }">
    <button ref="button" class="chip ad-chip" :class="{ warn: blocks, mini: compact }" type="button" :title="event.title" aria-haspopup="menu" :aria-expanded="open"
      :aria-controls="`${id}-menu`" @click="toggle" @keydown="onButtonKey">
      <span class="ad-t">{{ event.title }}</span><span class="ad-s">· {{ blocks ? t('allDay.blocks') : t('allDay.doesntBlock') }}</span>
    </button>
    <div v-show="open" :id="`${id}-menu`" ref="menu" class="pop" role="menu" :aria-label="t('allDay.menuLabel', { title: event.title })" :aria-busy="busy" @keydown="onMenuKey">
      <button class="mi" type="button" role="menuitemradio" tabindex="-1" :aria-checked="blocks" :aria-disabled="busy" @click="pick(true)">
        <span class="ic"><Icon v-if="blocks" name="check" :stroke="2.2" /></span>{{ t('allDay.blockMyDay') }}
      </button>
      <button class="mi" type="button" role="menuitemradio" tabindex="-1" :aria-checked="!blocks" :aria-disabled="busy" @click="pick(false)">
        <span class="ic"><Icon v-if="!blocks" name="check" :stroke="2.2" /></span>{{ t('allDay.dontBlock') }}
      </button>
      <button v-if="event.blocksOverride !== null" class="mi" type="button" role="menuitem" tabindex="-1" :aria-disabled="busy" @click="pick(null)">
        <span class="ic"></span>{{ t('allDay.useCalendar') }}
      </button>
    </div>
    <span v-if="failed" class="ad-err" role="alert">{{ t('allDay.failed') }}</span>
  </div>
</template>

<style scoped>
.ad { position: relative; display: inline-flex; flex-direction: column; align-items: flex-start; gap: 4px; max-inline-size: 100%; min-inline-size: 0; }
.ad-chip { max-inline-size: 100%; border: 0; font-family: inherit; cursor: pointer; }
.ad-chip:hover { filter: brightness(0.97); }
.ad-chip.mini { block-size: 18px; padding-inline: 6px; font-size: 11px; }
.ad-t { overflow: hidden; text-overflow: ellipsis; min-inline-size: 0; }
.ad-s { flex: none; opacity: 0.85; }
.ad-err { font-size: 12px; color: var(--danger-ink); }
.pop {
  position: absolute; inset-block-start: calc(100% + 6px); inset-inline-start: 0; z-index: 60; inline-size: max-content; min-inline-size: 200px;
  max-inline-size: calc(100vw - 32px); box-sizing: border-box; padding: 6px;
  background: var(--surface); border: 1px solid var(--line); border-radius: var(--radius); box-shadow: 0 12px 32px rgba(16, 24, 40, 0.16); color: var(--ink);
}
.mi {
  display: flex; align-items: center; gap: 10px; inline-size: 100%; min-block-size: 40px; box-sizing: border-box; padding-inline: 10px 14px; border: 0;
  border-radius: var(--radius-sm); background: transparent; color: var(--ink-2); font: inherit; font-weight: 500; text-decoration: none; text-align: start;
  white-space: nowrap; cursor: pointer;
}
.mi:hover, .mi:focus-visible { background: var(--hover); color: var(--ink); outline: none; }
.mi:focus-visible { box-shadow: inset 0 0 0 2px var(--accent); }
.mi[aria-checked='true'] { color: var(--accent-ink); }
.mi[aria-disabled='true'] { cursor: progress; }
.ic { display: inline-flex; flex: none; inline-size: 18px; block-size: 18px; color: var(--muted); }
.mi[aria-checked='true'] .ic { color: var(--accent); }
.ic svg { inline-size: 18px; block-size: 18px; }
</style>
