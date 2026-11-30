<script setup lang="ts">
import { ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import type { SlackSettings } from '../../api/sources'

/**
 * The admin's Slack settings (on Connections, in Slack's drawer): how long an unread or read DM or mention waits before
 * it counts as waiting on someone, channels to ignore, bots and reminders. Org-wide; saves all of them at once.
 */
const props = defineProps<{ settings: SlackSettings; busy?: boolean; errors?: Record<string, string[]> }>()
const emit = defineEmits<{ save: [settings: SlackSettings] }>()
const { t } = useI18n()

const form = ref({ ...props.settings, channels: props.settings.ignoredChannels.join('\n') })
watch(() => props.settings, (s) => (form.value = { ...s, channels: s.ignoredChannels.join('\n') }))

function save() {
  const { channels, ...rest } = form.value
  emit('save', { ...rest, ignoredChannels: channels.split('\n').map((c) => c.trim()).filter(Boolean) })
}
</script>

<template>
  <form class="mini" @submit.prevent="save">
    <p class="s">{{ t('slack.settings.waits') }}</p>
    <label class="field">{{ t('slack.settings.unreadWait') }}
      <input v-model.number="form.unreadWaitMinutes" name="unreadWaitMinutes" type="number" min="0" max="1440" step="5" required />
      <small class="s">{{ t('slack.settings.unreadWaitHint') }}</small>
    </label>
    <label class="field">{{ t('slack.settings.readWait') }}
      <input v-model.number="form.readWaitMinutes" name="readWaitMinutes" type="number" min="0" max="1440" step="5" required />
      <small class="s">{{ t('slack.settings.readWaitHint') }}</small>
      <small v-if="errors?.wait" class="error">{{ errors.wait[0] }}</small>
    </label>
    <label class="field">{{ t('slack.settings.ignoredChannels') }}
      <textarea v-model="form.channels" name="ignoredChannels" rows="3" dir="ltr" />
      <small class="s">{{ t('slack.settings.ignoredChannelsHint') }}</small>
      <small v-if="errors?.ignoredChannels" class="error">{{ errors.ignoredChannels[0] }}</small>
    </label>
    <label class="check"><input v-model="form.countBots" name="countBots" type="checkbox" /> {{ t('slack.settings.countBots') }}</label>
    <label class="check"><input v-model="form.reminders" name="reminders" type="checkbox" /> {{ t('slack.settings.reminders') }}</label>
    <div class="acts"><button class="btn pri" type="submit" :disabled="busy">{{ t('slack.settings.save') }}</button></div>
  </form>
</template>

<style scoped>
.mini { display: flex; flex-direction: column; gap: 10px; }
.field input, .field textarea { inline-size: 100%; box-sizing: border-box; }
.field input[type='number'] { inline-size: 120px; }
.check { display: flex; gap: 8px; align-items: center; }
.acts { display: flex; flex-wrap: wrap; gap: 8px; align-items: center; }
</style>
