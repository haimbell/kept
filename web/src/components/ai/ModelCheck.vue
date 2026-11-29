<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { aiApi, type AiProvider } from '../../api/ai'
import { modelOptions, parseModels, preselect, withDefault } from '../../lib/aiPresets'

/**
 * "Test key" and the default model, for the wizard's AI step and each provider in Settings → AI spend. The test lists
 * the vendor's models with the stored key (free; the key never comes back), then a picker sets the default: the
 * chosen model is saved first in the provider's list, which is the one every feature uses unless Settings says
 * otherwise. When the models can't be listed, the admin types them instead.
 */
const props = defineProps<{
  provider: AiProvider | null
  /** Gets the provider to test, e.g. saves the wizard's form first. Null: nothing to test yet. */
  prepare?: () => Promise<AiProvider | null>
  disabled?: boolean
}>()
const emit = defineEmits<{ saved: [provider: AiProvider] }>()
const { t } = useI18n()

const current = ref<AiProvider | null>(props.provider)
watch(() => props.provider, (p) => (current.value = p))
const busy = ref(false)
const saving = ref(false)
const check = ref<{ ok: boolean; text: string } | null>(null)
const listed = ref<string[]>([])
/** Set when the key works or the endpoint can't be judged, but the models couldn't be listed. */
const fallback = ref(false)
const chosen = ref('')
const typed = ref('')
const error = ref<string | null>(null)

const options = computed(() => modelOptions(current.value?.models ?? [], listed.value))

async function save(models: string[]) {
  const p = current.value
  if (!p) return
  saving.value = true
  error.value = null
  try {
    const updated = await aiApi.updateProvider(p.id, {
      kind: p.kind, name: p.name, endpoint: p.endpoint, models, enabledFeatures: p.enabledFeatures, prices: p.prices, enabled: p.enabled,
    })
    current.value = updated
    emit('saved', updated)
  } catch {
    error.value = t('aiProviders.saveFailed')
  } finally {
    saving.value = false
  }
}

async function test() {
  busy.value = true
  error.value = null
  check.value = null
  listed.value = []
  fallback.value = false
  try {
    const p = props.prepare ? await props.prepare() : current.value
    if (!p) return
    current.value = p
    const result = await aiApi.testProvider(p.id)
    check.value = { ok: result.ok, text: result.ok ? t('aiProviders.ok') : t(`aiProviders.problem.${result.problem ?? 'failed'}`) }
    if (result.models.length) {
      listed.value = result.models
      chosen.value = preselect(p.models, result.models) ?? ''
      // A provider saved without a model (a preset before its first test) gets the preselection right away.
      if (chosen.value && chosen.value !== p.models[0]) await save(withDefault(p.models, chosen.value))
    } else if (result.problem !== 'rejected') {
      fallback.value = true
      typed.value = p.models.join(', ')
    }
  } catch {
    error.value = t('aiProviders.testFailed')
  } finally {
    busy.value = false
  }
}

const pick = () => current.value && chosen.value && save(withDefault(current.value.models, chosen.value))
const saveTyped = () => save(parseModels(typed.value))
</script>

<template>
  <div class="model-check">
    <div class="test">
      <button class="btn" type="button" :disabled="busy || disabled" @click="test">{{ busy ? t('aiProviders.testing') : t('aiProviders.test') }}</button>
      <span v-if="check" class="chip" :class="check.ok ? 'ok' : 'warn'" role="status">{{ check.text }}</span>
    </div>
    <label v-if="listed.length" class="field">{{ t('aiProviders.model') }}
      <select v-model="chosen" name="model" dir="ltr" :disabled="saving" @change="pick">
        <option v-for="m in options" :key="m" :value="m">{{ m }}</option>
      </select>
      <small class="muted">{{ t('aiProviders.modelHint') }}</small>
    </label>
    <div v-else-if="fallback" class="typed">
      <label class="field">{{ t('aiProviders.typed') }}
        <input v-model="typed" name="models" dir="ltr" :placeholder="t('aiProviders.typedPlaceholder')" />
        <small class="muted">{{ t('aiProviders.typedHint') }}</small>
      </label>
      <button class="btn" type="button" :disabled="saving || !parseModels(typed).length" @click="saveTyped">{{ t('aiProviders.saveModels') }}</button>
    </div>
    <p v-if="current && current.kind !== 'anthropic' && !current.prices.length && (listed.length || fallback)" class="s muted">{{ t('aiProviders.noPrices') }}</p>
    <p v-if="error" class="error" role="alert">{{ error }}</p>
  </div>
</template>

<style scoped>
.model-check { display: flex; flex-direction: column; gap: 12px; }
.test { display: flex; flex-wrap: wrap; gap: 10px; align-items: center; }
.typed { display: flex; flex-wrap: wrap; gap: 10px; align-items: flex-end; }
.typed .field { flex: 1 1 260px; }
.model-check select { max-inline-size: 360px; }
.s, .error { margin: 0; }
</style>
