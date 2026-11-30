<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import type { TwentyInput } from '../../api/sources'

/**
 * The Twenty connection form (admin, on Connections): the workspace address Kept calls, an optional link address for
 * when people open Twenty somewhere else (an in-cluster service behind a public host), the API key, the tier field and
 * whether what Twenty added from email and calendar counts as clients.
 * Edits the parent's input in place, so the key link beside it follows the address as it is typed.
 */
defineProps<{
  /** A real CRM is connected: an empty key keeps the saved one. */
  keepKey?: boolean
  busy?: boolean
  errors?: Record<string, string[]>
}>()
const emit = defineEmits<{ save: []; cancel: [] }>()
const input = defineModel<TwentyInput>({ required: true })

const { t } = useI18n()
</script>

<template>
  <form class="mini" @submit.prevent="emit('save')">
    <label class="field">{{ t('connections.twentyUrl') }}<input v-model="input.baseUrl" type="url" required dir="ltr" /><small v-if="errors?.baseUrl" class="error">{{ errors.baseUrl[0] }}</small></label>
    <label class="field">{{ t('connections.twentyLinkUrl') }}<input v-model="input.linkUrl" type="url" dir="ltr" data-testid="twenty-link-url" /><small class="s">{{ t('connections.twentyLinkHint') }}</small><small v-if="errors?.linkUrl" class="error">{{ errors.linkUrl[0] }}</small></label>
    <label class="field">{{ t('connections.twentyKey') }}<input v-model="input.apiKey" type="password" autocomplete="off" dir="ltr" :placeholder="keepKey ? t('connections.keepKey') : ''" /><small v-if="errors?.apiKey" class="error">{{ errors.apiKey[0] }}</small></label>
    <label class="field">{{ t('connections.twentyTierField') }}<input v-model="input.tierField" dir="ltr" :placeholder="t('connections.twentyTierAuto')" /><small class="s">{{ t('connections.twentyTierHint') }}</small><small v-if="errors?.tierField" class="error">{{ errors.tierField[0] }}</small></label>
    <div class="field"><label class="check"><input v-model="input.includeAutoCreated" type="checkbox" data-testid="twenty-auto-created" />{{ t('connections.twentyAutoCreated') }}</label><small class="s">{{ t('connections.twentyAutoCreatedHint') }}</small></div>
    <div class="acts"><button class="btn" type="button" @click="emit('cancel')">{{ t('connections.cancel') }}</button><button class="btn pri" type="submit" :disabled="busy">{{ t('connections.save') }}</button></div>
  </form>
</template>

<style scoped>
.mini { display: flex; flex-direction: column; gap: 10px; }
.field input { inline-size: 100%; box-sizing: border-box; }
.check { display: flex; align-items: center; gap: 8px; }
.check input { inline-size: auto; }
.acts { display: flex; flex-wrap: wrap; gap: 8px; align-items: center; }
</style>
