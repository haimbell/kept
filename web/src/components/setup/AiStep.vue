<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { aiApi, type AiProvider, type AiSettings } from '../../api/ai'
import { ApiError } from '../../api/http'
import { aiPresets, defaultFeatures, preset, presetOf, type AiPresetId } from '../../lib/aiPresets'
import ModelCheck from '../ai/ModelCheck.vue'

/**
 * Wizard step "AI" (admins): add the org's AI key. Anthropic is preselected; OpenAI, xAI Grok, Google Gemini and
 * any OpenAI-compatible endpoint are the other options (Grok and Gemini are OpenAI-compatible with the endpoint
 * filled in). "Test key" saves the provider, lists the vendor's models with it and offers them as the default
 * model (see ModelCheck, which also shows the key's state and replaces a refused key). "Use a different provider"
 * removes the saved one and shows the form again. The monthly budget is set here too, with a default.
 *
 * Continue never traps the admin behind a key that doesn't work: with a refused or unchecked key they may go on, and
 * the state says AI stays off until a working key is added (Settings → AI and spend has the same controls). Only a
 * key that works but has no model yet asks for one, since the picker is right there.
 */
const { t } = useI18n()

/** The wizard's default cap, in the price table's currency (USD), until the admin changes it. */
const defaultBudget = 50

const providers = ref<AiProvider[]>([])
const settings = ref<AiSettings | null>(null)
const form = ref({ preset: 'anthropic' as AiPresetId, apiKey: '', endpoint: '' })
const budget = ref(String(defaultBudget))
const errors = ref<Record<string, string[]>>({})
const error = ref<string | null>(null)
const loaded = ref(false)

onMounted(async () => {
  const [p, s] = await Promise.all([aiApi.providers().catch(() => []), aiApi.settings().catch(() => null)])
  providers.value = p
  settings.value = s
  if (s?.monthlyBudget != null) budget.value = String(s.monthlyBudget)
  loaded.value = true
})

const existing = computed(() => providers.value[0] ?? null)
const chosen = computed(() => preset(form.value.preset))
const canTest = computed(() => !!existing.value || !!form.value.apiKey.trim() || !chosen.value.needsKey)

/** Adds the provider from the form when there isn't one yet. Null when the form can't be saved. */
async function ensureProvider(): Promise<AiProvider | null> {
  if (existing.value) return existing.value
  errors.value = {}
  error.value = null
  const p = chosen.value
  if (!form.value.apiKey.trim() && p.needsKey) {
    error.value = t('setup.wizard.ai.needKey')
    return null
  }
  try {
    const created = await aiApi.addProvider({
      kind: p.kind,
      name: t(`aiProviders.presets.${p.id}`),
      endpoint: p.endpoint ?? (form.value.endpoint.trim() || null),
      apiKey: form.value.apiKey.trim() || null,
      // Anthropic starts with Kept's Claude models; the others get theirs from "Test key".
      models: [],
      enabledFeatures: defaultFeatures(),
    })
    providers.value = [created]
    form.value.apiKey = ''
    return created
  } catch (e) {
    if (e instanceof ApiError && e.status === 400) {
      errors.value = e.fieldErrors
      return null
    }
    throw e
  }
}

const prepare = async () => {
  try {
    return await ensureProvider()
  } catch {
    error.value = t('setup.wizard.failed')
    return null
  }
}

async function saveBudget() {
  const value = budget.value.trim() === '' ? null : Number(budget.value)
  if (settings.value && value !== settings.value.monthlyBudget && (value === null || Number.isFinite(value))) {
    settings.value = await aiApi.saveSettings({ ...settings.value, monthlyBudget: value })
  }
}

async function save(): Promise<boolean> {
  error.value = null
  const provider = await ensureProvider()
  if (!provider) return false
  // Every feature needs a model; Anthropic has Kept's defaults, the others one picked or typed after "Test key". A
  // key that doesn't work yet doesn't hold the wizard up: AI just stays off until it does (the state says so).
  if (provider.keyStatus === 'ok' && !provider.models.length && provider.kind !== 'anthropic') {
    error.value = t('aiProviders.needModel')
    return false
  }
  await saveBudget()
  return true
}

/** Removes the saved provider so another can be chosen; the form comes back with the same preset. */
async function switchProvider() {
  const p = existing.value
  if (!p || !window.confirm(t('setup.wizard.ai.confirmSwitch', { name: p.name }))) return
  error.value = null
  try {
    await aiApi.removeProvider(p.id)
    form.value = { preset: presetOf(p), apiKey: '', endpoint: '' }
    providers.value = []
  } catch {
    error.value = t('setup.wizard.failed')
  }
}

defineExpose({ save })
</script>

<template>
  <div class="ai">
    <div>
      <h1 class="h1">{{ t('setup.wizard.ai.title') }}</h1>
      <p class="muted lead">{{ t('setup.wizard.ai.lead') }}</p>
    </div>

    <template v-if="!existing">
      <fieldset class="field">
        <legend>{{ t('setup.wizard.ai.provider') }}</legend>
        <div class="pills">
          <label v-for="p in aiPresets" :key="p.id" class="pill" :class="{ on: form.preset === p.id }" :data-preset="p.id"><input v-model="form.preset" type="radio" name="preset" :value="p.id" />{{ t(`aiProviders.presets.${p.id}`) }}</label>
        </div>
      </fieldset>
      <label class="field">{{ t('setup.wizard.ai.key') }}
        <input v-model="form.apiKey" type="password" name="apiKey" autocomplete="off" dir="ltr" :required="chosen.needsKey" />
        <small v-if="errors.apiKey" class="error">{{ errors.apiKey[0] }}</small>
        <small v-else class="muted">{{ t(`aiProviders.keyHint.${chosen.id}`) }}<template v-if="chosen.keyUrl"> <a :href="chosen.keyUrl" target="_blank" rel="noopener noreferrer" data-key-link>{{ t(`aiProviders.keyLink.${chosen.id}`) }}</a></template></small>
      </label>
      <label v-if="!chosen.endpoint && chosen.kind === 'openAiCompatible'" class="field">{{ t('setup.wizard.ai.endpoint') }}
        <input v-model="form.endpoint" type="url" dir="ltr" placeholder="http://ollama:11434/v1" />
        <small v-if="errors.endpoint" class="error">{{ errors.endpoint[0] }}</small>
      </label>
    </template>

    <ModelCheck :provider="existing" :prepare="prepare" :disabled="!canTest" can-switch context="setup" @saved="(p) => (providers = [p])" @switch="switchProvider" />

    <label class="field budget">{{ t('setup.wizard.ai.budget') }}
      <input v-model="budget" type="number" min="0" step="1" inputmode="decimal" dir="ltr" />
      <small class="muted">{{ t('setup.wizard.ai.budgetHint') }}</small>
    </label>
    <div class="info" role="note">{{ t('setup.wizard.ai.budgetLine') }}</div>
    <p v-if="error" class="error" role="alert">{{ error }}</p>
    <p class="s"><RouterLink :to="{ name: 'settings-ai-spend' }">{{ t('setup.wizard.ai.more') }}</RouterLink></p>
  </div>
</template>

<style scoped>
.ai { display: flex; flex-direction: column; gap: 18px; }
.lead { margin: 6px 0 0; }
.pill input { accent-color: var(--accent); }
.pill.on { border-color: var(--accent); background: var(--deadline-bg); color: var(--due-ink); }
.budget { max-inline-size: 220px; }
.info { padding-block: 12px; padding-inline: 14px; border-radius: 10px; background: var(--strict-bg); color: var(--strict-ink); font-size: 13px; }
.s, .error { margin: 0; }
</style>
