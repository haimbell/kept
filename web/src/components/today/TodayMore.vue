<script setup lang="ts">
import { useId } from 'vue'
import { useI18n } from 'vue-i18n'
import { useMenuButton } from '../../composables/useMenuButton'
import Icon from '../Icon.vue'

/**
 * The day's "More" menu (design: D · Today only), which keeps the header to the date, Add and Day/Week: Actual time
 * (a checkbox item that switches to the actual-time view and back), Read aloud, and Ask your chatbot. While actual time
 * is on, the header also shows an "Actual time" chip that turns it off. Keyboard and pointer behave as in ProfileMenu.
 */
const props = defineProps<{ actual: boolean; date?: string; canRead: boolean }>()
const emit = defineEmits<{ read: [] }>()
const { t } = useI18n()
const { open, button, menu, hide, toggle, onButtonKey, onMenuKey } = useMenuButton()
const id = `more-${useId()}`

function read() {
  hide()
  emit('read')
}
const dateQuery = () => (props.date ? { date: props.date } : {})
</script>

<template>
  <div class="more">
    <button ref="button" class="btn sm more-btn" type="button" :aria-label="t('today.moreLabel')" :title="t('today.moreLabel')" aria-haspopup="menu"
      :aria-expanded="open" :aria-controls="`${id}-menu`" @click="toggle" @keydown="onButtonKey">
      <Icon name="more" :stroke="2.4" /><span class="label">{{ t('today.more') }}</span>
    </button>
    <div v-show="open" :id="`${id}-menu`" ref="menu" class="pop" role="menu" :aria-label="t('today.moreLabel')" @keydown="onMenuKey">
      <RouterLink class="mi" role="menuitemcheckbox" tabindex="-1" :aria-checked="actual" :to="{ name: actual ? 'today' : 'today-actual', query: dateQuery() }"
        @click="hide()">
        <span class="ic"><Icon v-if="actual" name="check" :stroke="2.2" /></span>{{ t('today.actual') }}
      </RouterLink>
      <button v-if="canRead" class="mi" type="button" role="menuitem" tabindex="-1" :aria-label="t('today.readAloudLabel')" @click="read">
        <span class="ic"><Icon name="speaker" /></span>{{ t('today.readAloud') }}
      </button>
      <RouterLink class="mi" role="menuitem" tabindex="-1" :to="{ name: 'settings-chatbot' }" @click="hide()">
        <span class="ic"><Icon name="bot" /></span>{{ t('today.askChatbot') }}
      </RouterLink>
    </div>
  </div>
</template>

<style scoped>
.more { position: relative; }
.more-btn { gap: 6px; }
.pop {
  position: absolute; inset-block-start: calc(100% + 6px); inset-inline-end: 0; z-index: 60; inline-size: max-content; min-inline-size: 200px;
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
.ic { display: inline-flex; flex: none; inline-size: 18px; block-size: 18px; color: var(--muted); }
.mi[aria-checked='true'] .ic { color: var(--accent); }
.ic svg { inline-size: 18px; block-size: 18px; }
@media (max-width: 720px) {
  /* On a phone the menu drops from the header's start edge (the page header is positioned), so it never leaves the screen. */
  .more { position: static; }
  .pop { inset-block-start: calc(100% + 6px); inset-inline: 0 auto; }
  .more-btn { inline-size: 44px; block-size: 44px; padding: 0; justify-content: center; }
  .more-btn .label { display: none; }
}
</style>
