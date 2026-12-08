<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { morningApi, type MorningMessage } from '../../api/morning'
import Icon from '../Icon.vue'
import CleanupDialog from './CleanupDialog.vue'
import { useLive } from '../../lib/live'
import { currentUser } from '../../session'

/**
 * The morning message at the top of Today, once: what changed since the person last looked ("Since yesterday: Acme
 * renewal moved to 14:00 · 2 new from Gmail"), or when their first block is. Dismissing it hides it for good.
 * The same text went out as a push when they have Morning on (My settings → Notifications). With tasks past their
 * deadline it also offers the cleanup ("Cleanup: 9 past their deadline"), which opens the run-through.
 */
const emit = defineEmits<{ changed: [] }>()
const { t } = useI18n()
const message = ref<MorningMessage | null>(null)
const cleaning = ref(false)

async function load() {
  try {
    message.value = await morningApi.today()
  } catch {
    // A missing morning line is not worth an error on Today.
  }
}
onMounted(load)
useLive(['attention'], load, { person: () => currentUser.value?.id })

/** After saving the cleanup the line counts only what was skipped, and Today reloads with the rebuilt plan. */
function cleaned(left: number) {
  if (message.value) message.value = { ...message.value, cleanup: left }
  emit('changed')
}

async function dismiss() {
  const m = message.value
  if (!m) return
  message.value = null
  try {
    await morningApi.dismiss(m.id)
  } catch {
    message.value = m
  }
}
</script>

<template>
  <div v-if="message" class="morning" role="status">
    <span class="m-t">{{ message.text }}</span>
    <button v-if="message.cleanup > 0" class="btn soft sm m-c" type="button" @click="cleaning = true">{{ t('today.cleanup.open', { n: message.cleanup }) }}</button>
    <button class="m-x" type="button" :aria-label="t('today.morning.dismiss')" :title="t('today.morning.dismiss')" @click="dismiss"><Icon name="close" /></button>
  </div>
  <CleanupDialog v-if="cleaning" @close="cleaning = false" @changed="cleaned" />
</template>

<style scoped>
.morning {
  display: flex; align-items: center; gap: 12px; padding-block: 10px; padding-inline: 16px 8px; margin-block-end: 12px;
  border-radius: var(--radius); background: var(--surface); border: 1px solid var(--line); border-inline-start: 3px solid var(--accent);
  box-shadow: var(--shadow-card);
}
.m-t { flex: 1 1 auto; min-inline-size: 0; font-size: 14px; color: var(--ink-2); }
.m-c { flex: none; }
.m-x {
  display: inline-flex; align-items: center; justify-content: center; flex: none; inline-size: 32px; block-size: 32px; border: 0; border-radius: var(--radius-sm);
  background: transparent; color: var(--muted); cursor: pointer;
}
.m-x:hover { background: var(--hover); color: var(--ink); }
.m-x :deep(svg) { inline-size: 16px; block-size: 16px; }
@media (max-width: 720px) {
  .morning { flex-wrap: wrap; }
  .m-t { flex-basis: calc(100% - 44px); }
  .m-c { order: 3; }
}
</style>
