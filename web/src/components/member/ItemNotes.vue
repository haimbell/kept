<script setup lang="ts">
import SampleLinkChip from '../sample/SampleLinkChip.vue'
import { isSampleUrl } from '../../lib/sample'
import { ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiError } from '../../api/http'
import type { ItemDetails } from '../../api/member'

/**
 * What a recurring item or a constant is for: its note and link, edited in place. Empty, it says so plainly and
 * offers to add one or (for recurring work) to remove the item, so no block on the day stays a meaningless box.
 * `save` resolves when the server took it; a rejection shows the error and keeps the form open.
 */
const props = withDefaults(defineProps<{
  note: string | null | undefined
  link: string | null | undefined
  kind: 'recurring' | 'constant'
  canEdit?: boolean
  save?: (body: { note: string | null; link: string | null }) => Promise<unknown>
  remove?: (() => void) | null
}>(), { canEdit: true, save: undefined, remove: null })
const { t } = useI18n()

const editing = ref(false)
const busy = ref(false)
const error = ref<string | null>(null)
const draft = ref<ItemDetails>({ note: '', link: '' })
watch(() => [props.note, props.link], () => (editing.value = false))

function start() {
  draft.value = { note: props.note ?? '', link: props.link ?? '' }
  error.value = null
  editing.value = true
}

async function submit() {
  if (!props.save) return
  busy.value = true
  error.value = null
  try {
    await props.save({ note: draft.value.note?.trim() || null, link: draft.value.link?.trim() || null })
    editing.value = false
  } catch (e) {
    error.value = e instanceof ApiError && e.status === 400 ? (Object.values(e.fieldErrors)[0]?.[0] ?? t('itemNotes.failed')) : t('itemNotes.failed')
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <section class="notes" data-section="item-notes">
    <form v-if="editing" class="form" @submit.prevent="submit">
      <label class="field"><span class="muted s">{{ t('itemNotes.note') }}</span>
        <textarea v-model="draft.note" maxlength="500" rows="3" dir="auto" :placeholder="t('itemNotes.notePlaceholder')"></textarea>
      </label>
      <label class="field"><span class="muted s">{{ t('itemNotes.link') }}</span>
        <input v-model="draft.link" type="url" maxlength="2000" dir="ltr" :placeholder="t('itemNotes.linkPlaceholder')" />
      </label>
      <p v-if="error" class="error s" role="alert">{{ error }}</p>
      <div class="chips">
        <button class="btn sm pri" type="submit" :disabled="busy">{{ t('itemNotes.save') }}</button>
        <button class="btn sm" type="button" :disabled="busy" @click="editing = false">{{ t('itemNotes.cancel') }}</button>
      </div>
    </form>
    <template v-else-if="note || link">
      <p v-if="note" class="body" dir="auto">{{ note }}</p>
      <div class="chips">
        <SampleLinkChip v-if="isSampleUrl(link)" />
        <a v-else-if="link" class="btn sm" :href="link" target="_blank" rel="noopener noreferrer">{{ t('itemNotes.open') }} ↗</a>
        <button v-if="canEdit && save" class="btn sm" type="button" @click="start">{{ t('itemNotes.edit') }}</button>
      </div>
    </template>
    <template v-else>
      <p class="s muted" data-empty>{{ kind === 'recurring' ? t('itemNotes.emptyRecurring') : t('itemNotes.emptyConstant') }}</p>
      <div v-if="canEdit && save" class="chips">
        <button class="btn sm" type="button" @click="start">{{ t('itemNotes.add') }}</button>
        <button v-if="remove" class="btn sm" type="button" @click="remove()">{{ t('itemNotes.remove') }}</button>
      </div>
    </template>
  </section>
</template>

<style scoped>
.notes { display: flex; flex-direction: column; gap: 8px; }
.notes p { margin: 0; }
.body { white-space: pre-line; font-size: 13px; overflow-wrap: anywhere; }
.form { display: flex; flex-direction: column; gap: 8px; }
.field { display: flex; flex-direction: column; gap: 4px; }
.field textarea, .field input { font: inherit; font-size: 13px; border: 1px solid var(--line-2); border-radius: 6px; padding: 6px 8px; inline-size: 100%; box-sizing: border-box; }
.chips { gap: 8px; }
</style>
