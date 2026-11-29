<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { morningApi, type MorningMessage } from '../../api/morning'
import Icon from '../Icon.vue'

/**
 * The morning message at the top of Today, once: what changed since the person last looked ("Since yesterday: Acme
 * renewal moved to 14:00 · 2 new from Gmail"), or when their first block is. Dismissing it hides it for good.
 * The same text went out as a push when they have Morning on (My settings → Notifications).
 */
const { t } = useI18n()
const message = ref<MorningMessage | null>(null)

onMounted(async () => {
  try {
    message.value = await morningApi.today()
  } catch {
    // A missing morning line is not worth an error on Today.
  }
})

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
    <button class="m-x" type="button" :aria-label="t('today.morning.dismiss')" :title="t('today.morning.dismiss')" @click="dismiss"><Icon name="close" /></button>
  </div>
</template>

<style scoped>
.morning {
  display: flex; align-items: center; gap: 12px; padding-block: 10px; padding-inline: 16px 8px; margin-block-end: 12px;
  border-radius: var(--radius); background: var(--surface); border: 1px solid var(--line); border-inline-start: 3px solid var(--accent);
  box-shadow: var(--shadow-card);
}
.m-t { flex: 1 1 auto; min-inline-size: 0; font-size: 14px; color: var(--ink-2); }
.m-x {
  display: inline-flex; align-items: center; justify-content: center; flex: none; inline-size: 32px; block-size: 32px; border: 0; border-radius: var(--radius-sm);
  background: transparent; color: var(--muted); cursor: pointer;
}
.m-x:hover { background: var(--hover); color: var(--ink); }
.m-x :deep(svg) { inline-size: 16px; block-size: 16px; }
</style>
