<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { MyReminderLevel } from '../../api/notifications'
import { levelName, ownLevelLines } from '../../lib/reminders'

/**
 * My settings → Notifications: the person's own reminder level for tasks someone gives them, read-only. Its name, how
 * often it reminds, whether also at the end of their blocks and by Slack, and that their manager sets it. Nothing of
 * what the manager tracks on Team.
 */
const props = defineProps<{ level: MyReminderLevel }>()
const { t, locale } = useI18n()
const name = computed(() => levelName(props.level, t))
const lines = computed(() => ownLevelLines(props.level, t, locale.value))
</script>

<template>
  <div>
    <h2 id="own-level-h" class="h2">{{ t('notifications.ownLevel.title') }}</h2>
    <p class="s">{{ t('notifications.ownLevel.lead') }}</p>
  </div>
  <div class="level">
    <b class="name">{{ name }}</b>
    <ul class="lines">
      <li v-for="line in lines" :key="line">{{ line }}</li>
    </ul>
  </div>
  <p class="s set-by">{{ t('notifications.ownLevel.setBy') }}</p>
</template>

<style scoped>
.h2 { margin: 0; font-size: 18px; }
.s { margin: 4px 0 0; }
.level { display: flex; flex-direction: column; gap: 6px; padding: 14px; border: 1px solid var(--line); border-radius: var(--radius-sm); background: var(--bg); }
.name { font-size: 15px; }
.lines { margin: 0; padding-inline-start: 18px; display: flex; flex-direction: column; gap: 2px; font-size: 14px; }
.set-by { margin: 0; }
</style>
