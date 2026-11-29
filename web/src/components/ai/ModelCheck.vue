<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { aiApi, type AiProvider, type ModelPrice } from '../../api/ai'
import { ApiError } from '../../api/http'
import { modelOptions, parseModels, preselect, preset, presetOf, withDefault } from '../../lib/aiPresets'
import { priceFor } from '../../lib/aiPrices'
import ModelPriceForm from './ModelPriceForm.vue'

/**
 * The key's state, "Test key" and the default model, for the wizard's AI step and each provider in Settings → AI and
 * spend. The state comes from the server's last check: connected only after a test passed, "not tested yet" before,
 * and a refused key (401/403) is an error with the likely reasons, a link to the vendor's key page and "Replace key"
 * right there. A vendor that couldn't be reached (network, timeout, 5xx) is "try again", never "refused".
 * The test lists the vendor's models with the stored key (free; the key never comes back), then a picker sets the
 * default: the chosen model is saved first in the provider's list. When the models can't be listed, the admin types them.
 */
const props = defineProps<{
  provider: AiProvider | null
  /** Gets the provider to test, e.g. saves the wizard's form first. Null: nothing to test yet. */
  prepare?: () => Promise<AiProvider | null>
  disabled?: boolean
  /** The wizard offers "Use a different provider" (it removes this one and shows the form again). */
  canSwitch?: boolean
  /** Where the "AI stays off" note sends them. */
  context?: 'setup' | 'settings'
}>()
const emit = defineEmits<{ saved: [provider: AiProvider]; switch: [] }>()
const { t } = useI18n()

const current = ref<AiProvider | null>(props.provider)
watch(() => props.provider, (p) => (current.value = p))
const busy = ref(false)
const saving = ref(false)
const listed = ref<string[]>([])
/** Set when the key works or the endpoint can't be judged, but the models couldn't be listed. */
const fallback = ref(false)
const chosen = ref('')
const typed = ref('')
const error = ref<string | null>(null)
const replacing = ref(false)
const newKey = ref('')
const keyError = ref<string | null>(null)
const defaults = ref<ModelPrice[] | null>(null)

const options = computed(() => modelOptions(current.value?.models ?? [], listed.value))
const vendor = computed(() => (current.value ? preset(presetOf(current.value)) : null))
const status = computed(() => current.value?.keyStatus ?? 'untested')
const tone = computed(() => ({ ok: 'ok', untested: 'neutral', rejected: 'bad', unreachable: 'warn', failed: 'warn' })[status.value])
const title = computed(() => {
  const p = current.value
  if (!p) return ''
  const name = p.name
  const hint = p.keyHint
  switch (status.value) {
    case 'ok':
      return hint ? t('aiProviders.state.ok', { name, hint }) : t('aiProviders.state.okNoKey', { name })
    case 'rejected':
      return hint ? t('aiProviders.state.rejected', { name, hint }) : t('aiProviders.state.rejectedNoKey', { name })
    case 'unreachable':
      return t('aiProviders.state.unreachable', { name })
    case 'failed':
      return t('aiProviders.state.failed', { name })
    default:
      return hint ? t('aiProviders.state.untested', { name, hint }) : t('aiProviders.state.untestedNoKey', { name })
  }
})
const detail = computed(() => (status.value === 'rejected' || status.value === 'unreachable' || status.value === 'failed'
  ? t(`aiProviders.state.${status.value}Detail`, { name: current.value?.name ?? '' })
  : null))
/** The default model, when nothing prices it: its spend wouldn't count toward the budget. */
const unpricedModel = computed(() => {
  const p = current.value
  const model = p?.models[0]
  if (!p || !model || !defaults.value) return null
  return priceFor(p, model, defaults.value).source === null ? model : null
})

watch(() => current.value?.models[0], async (model) => {
  if (model && !defaults.value) defaults.value = await aiApi.prices().catch(() => null)
})

function update(p: AiProvider) {
  current.value = p
  emit('saved', p)
}

async function save(models: string[]) {
  const p = current.value
  if (!p) return
  saving.value = true
  error.value = null
  try {
    update(await aiApi.updateProvider(p.id, {
      kind: p.kind, name: p.name, endpoint: p.endpoint, models, enabledFeatures: p.enabledFeatures, prices: p.prices, enabled: p.enabled,
    }))
  } catch {
    error.value = t('aiProviders.saveFailed')
  } finally {
    saving.value = false
  }
}

async function test() {
  busy.value = true
  error.value = null
  listed.value = []
  fallback.value = false
  try {
    const p = props.prepare ? await props.prepare() : current.value
    if (!p) return
    current.value = p
    const result = await aiApi.testProvider(p.id)
    update(result.provider ?? { ...p, keyStatus: result.ok ? 'ok' : result.problem ?? 'failed' })
    if (result.models.length) {
      listed.value = result.models
      chosen.value = preselect(p.models, result.models) ?? ''
      // A provider saved without a model (a preset before its first test) gets the preselection right away.
      if (chosen.value && chosen.value !== p.models[0]) await save(withDefault(p.models, chosen.value))
    } else if (result.ok || result.problem === 'failed') {
      // The key works (or an endpoint answered oddly) but listed nothing: type the models instead.
      fallback.value = true
      typed.value = p.models.join(', ')
    }
  } catch {
    error.value = t('aiProviders.testFailed')
  } finally {
    busy.value = false
  }
}

async function replaceKey() {
  const p = current.value
  if (!p || !newKey.value.trim()) return
  keyError.value = null
  busy.value = true
  try {
    update(await aiApi.replaceKey(p.id, newKey.value.trim()))
    newKey.value = ''
    replacing.value = false
  } catch (e) {
    keyError.value = e instanceof ApiError && e.fieldErrors.apiKey ? e.fieldErrors.apiKey[0]! : t('aiProviders.saveFailed')
    return
  } finally {
    busy.value = false
  }
  await test()
}

const pick = () => current.value && chosen.value && save(withDefault(current.value.models, chosen.value))
const saveTyped = () => save(parseModels(typed.value))
</script>

<template>
  <div class="model-check">
    <div v-if="current" class="state" :class="tone" :data-key-state="status" :role="status === 'rejected' ? 'alert' : 'status'">
      <span class="dot" aria-hidden="true"></span>
      <div class="state-text">
        <p class="state-title">{{ title }}</p>
        <p v-if="detail" class="state-detail">{{ detail }}</p>
        <p v-if="status === 'rejected' && vendor?.keyUrl" class="state-detail">
          <a :href="vendor.keyUrl" target="_blank" rel="noopener noreferrer" data-key-link>{{ t(`aiProviders.keyLink.${vendor.id}`) }}</a>
        </p>
        <p v-if="status === 'rejected'" class="state-detail off" data-ai-off>{{ t(context === 'setup' ? 'aiProviders.state.offSetup' : 'aiProviders.state.offSettings') }}</p>
      </div>
    </div>

    <div class="test">
      <button class="btn" :class="{ pri: status === 'untested' && !replacing }" type="button" :disabled="busy || disabled" @click="test">
        {{ busy ? t('aiProviders.testing') : current && status !== 'untested' ? t('aiProviders.testAgain') : t('aiProviders.test') }}
      </button>
      <button v-if="current && !replacing" class="btn" :class="{ pri: status === 'rejected' }" type="button" data-replace-key :disabled="busy" @click="replacing = true">
        {{ t('aiProviders.replaceKey') }}
      </button>
      <button v-if="current && canSwitch" class="link" type="button" data-switch :disabled="busy" @click="emit('switch')">{{ t('aiProviders.switch') }}</button>
    </div>

    <form v-if="current && replacing" class="replace" @submit.prevent="replaceKey">
      <label class="field">{{ t('aiProviders.newKey') }}
        <input v-model="newKey" type="password" name="newApiKey" autocomplete="off" dir="ltr" required />
        <small v-if="keyError" class="error">{{ keyError }}</small>
        <small v-else-if="vendor" class="muted">{{ t(`aiProviders.keyHint.${vendor.id}`) }}<template v-if="vendor.keyUrl"> <a :href="vendor.keyUrl" target="_blank" rel="noopener noreferrer">{{ t(`aiProviders.keyLink.${vendor.id}`) }}</a></template></small>
      </label>
      <div class="replace-btns">
        <button class="btn" type="button" @click="replacing = false; newKey = ''">{{ t('aiProviders.cancel') }}</button>
        <button class="btn pri" type="submit" :disabled="busy || !newKey.trim()">{{ t('aiProviders.saveAndTest') }}</button>
      </div>
    </form>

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

    <div v-if="current && unpricedModel" class="unpriced" role="note" data-unpriced>
      <p class="state-title">{{ t('aiPrices.noPrice', { model: unpricedModel }) }}</p>
      <p class="state-detail">{{ t('aiPrices.noPriceDetail') }}</p>
      <ModelPriceForm :key="unpricedModel" :provider-id="current.id" :model="unpricedModel" @saved="update" />
    </div>
    <p v-if="error" class="error" role="alert">{{ error }}</p>
  </div>
</template>

<style scoped>
.model-check { display: flex; flex-direction: column; gap: 12px; }
.state, .unpriced { display: flex; gap: 10px; align-items: flex-start; padding-block: 12px; padding-inline: 14px; border-radius: var(--radius); border-inline-start: 3px solid transparent; }
.unpriced { flex-direction: column; gap: 6px; background: var(--warn-bg); color: var(--warn-ink); border-inline-start-color: var(--warn); }
.state.ok { background: var(--ok-bg); color: var(--ok-ink); border-inline-start-color: var(--ok); }
.state.neutral { background: var(--neutral-bg); color: var(--neutral-ink); border-inline-start-color: var(--line-2); }
.state.warn { background: var(--warn-bg); color: var(--warn-ink); border-inline-start-color: var(--warn); }
.state.bad { background: var(--danger-bg); color: var(--danger-ink); border-inline-start-color: var(--danger); }
.dot { inline-size: 10px; block-size: 10px; margin-block-start: 5px; border-radius: 50%; background: currentColor; flex: none; }
.state.ok .dot { background: var(--ok); }
.state.bad .dot { background: var(--danger); }
.state.warn .dot { background: var(--warn); }
.state-text { display: flex; flex-direction: column; gap: 4px; min-inline-size: 0; }
.state-title { margin: 0; font-weight: 600; }
.state-detail { margin: 0; font-size: 13px; }
.state.bad a { color: var(--danger-ink); text-decoration: underline; font-weight: 500; }
.off { font-weight: 500; }
.test { display: flex; flex-wrap: wrap; gap: 10px; align-items: center; }
.test .link { margin: 0; }
.replace { display: flex; flex-wrap: wrap; gap: 10px; align-items: flex-end; }
.replace .field { flex: 1 1 280px; }
.replace-btns { display: flex; gap: 8px; }
.typed { display: flex; flex-wrap: wrap; gap: 10px; align-items: flex-end; }
.typed .field { flex: 1 1 260px; }
.model-check select { max-inline-size: 360px; }
.s, .error { margin: 0; }
</style>
