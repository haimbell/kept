<script setup lang="ts">
import { ref } from 'vue'
import { useI18n } from 'vue-i18n'
import Icon from '../Icon.vue'

/**
 * Today with no sources connected: one quiet line saying work comes in by itself once tools are connected, with the
 * link to do it. Dismissing it hides it for good in this browser (connecting a source makes it moot anyway).
 */
const KEY = 'kept.sourcesHint.dismissed'
const { t } = useI18n()

function readDismissed() {
  try {
    return globalThis.localStorage?.getItem(KEY) === '1'
  } catch {
    return false
  }
}
const dismissed = ref(readDismissed())
function dismiss() {
  dismissed.value = true
  try {
    globalThis.localStorage?.setItem(KEY, '1')
  } catch {
    // Private mode or blocked storage: hidden for this visit only.
  }
}
</script>

<template>
  <p v-if="!dismissed" class="hint" role="note">
    <span class="txt">{{ t('sources.none') }} <RouterLink :to="{ name: 'settings-connections' }">{{ t('sources.connectFirst') }}</RouterLink></span>
    <button class="x" type="button" :aria-label="t('sources.dismissLabel')" :title="t('sources.dismiss')" @click="dismiss"><Icon name="close" :stroke="2" /></button>
  </p>
</template>

<style scoped>
.hint { display: flex; align-items: flex-start; gap: 8px; margin: 0 0 16px; color: var(--muted); font-size: 13px; }
.txt { flex: 1 1 auto; min-inline-size: 0; padding-block-start: 3px; }
.txt a { font-weight: 500; }
.x { display: inline-flex; align-items: center; justify-content: center; flex: none; inline-size: 26px; block-size: 26px; padding: 0; border: 0; border-radius: 6px; background: none; color: var(--faint); cursor: pointer; }
.x:hover { background: var(--hover); color: var(--ink); }
.x svg { inline-size: 14px; block-size: 14px; }
</style>
