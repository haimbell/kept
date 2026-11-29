<script setup lang="ts">
import { ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { aiApi, type AiProvider, type ModelPrice } from '../../api/ai'
import { parsePrice } from '../../lib/aiPrices'

/**
 * Input and output price (USD per million tokens) for one model on one provider, saved as the admin's own price.
 * Cached prompt tokens are priced as input, which can only overstate spend. Used for "no price set" models and to
 * override Kept's table.
 */
const props = defineProps<{ providerId: string; model: string; current?: ModelPrice | null }>()
const emit = defineEmits<{ saved: [provider: AiProvider] }>()
const { t } = useI18n()

const input = ref(props.current ? String(props.current.inputPerMillion) : '')
const output = ref(props.current ? String(props.current.outputPerMillion) : '')
const busy = ref(false)
const error = ref<string | null>(null)

async function save() {
  const i = parsePrice(input.value)
  const o = parsePrice(output.value)
  if (i === null || o === null) {
    error.value = t('aiPrices.invalid')
    return
  }
  busy.value = true
  error.value = null
  try {
    emit('saved', await aiApi.setPrice(props.providerId, { model: props.model, inputPerMillion: i, outputPerMillion: o, cachedPerMillion: i, speechPerMillionCharacters: 0 }))
  } catch {
    error.value = t('aiPrices.saveFailed')
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <form class="price-form" data-price-form @submit.prevent="save">
    <label class="field">{{ t('aiPrices.input') }}
      <input v-model="input" type="number" min="0" step="any" inputmode="decimal" dir="ltr" name="inputPerMillion" required />
    </label>
    <label class="field">{{ t('aiPrices.output') }}
      <input v-model="output" type="number" min="0" step="any" inputmode="decimal" dir="ltr" name="outputPerMillion" required />
    </label>
    <button class="btn sm" type="submit" :disabled="busy">{{ t('aiPrices.set') }}</button>
    <small v-if="error" class="error" role="alert">{{ error }}</small>
  </form>
</template>

<style scoped>
.price-form { display: flex; flex-wrap: wrap; gap: 8px; align-items: flex-end; }
.price-form .field { flex: 0 1 150px; font-size: 12px; }
.price-form .error { flex-basis: 100%; }
</style>
