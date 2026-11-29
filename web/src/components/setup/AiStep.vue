<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { aiApi, aiFeatures, type AiProvider, type AiProviderKind, type AiSettings } from '../../api/ai'
import { ApiError } from '../../api/http'

/**
 * Wizard step "AI" (admins): add the org's AI key. Anthropic is preselected; OpenAI and any OpenAI-compatible
 * endpoint are the other options. "Test key" saves the provider, then asks the server to list the vendor's models
 * with it (free, and the key never comes back). The monthly budget is set here too, with a default.
 */
const { t } = useI18n()

/** The wizard's default cap, in the price table's currency (USD), until the admin changes it. */
const defaultBudget = 50
const kinds: AiProviderKind[] = ['anthropic', 'openAi', 'openAiCompatible']

const providers = ref<AiProvider[]>([])
const settings = ref<AiSettings | null>(null)
const form = ref({ kind: 'anthropic' as AiProviderKind, apiKey: '', endpoint: '', models: '' })
const budget = ref(String(defaultBudget))
const errors = ref<Record<string, string[]>>({})
const error = ref<string | null>(null)
const busy = ref(false)
const check = ref<{ ok: boolean; text: string } | null>(null)
const loaded = ref(false)

onMounted(async () => {
  const [p, s] = await Promise.all([aiApi.providers().catch(() => []), aiApi.settings().catch(() => null)])
  providers.value = p
  settings.value = s
  if (s?.monthlyBudget != null) budget.value = String(s.monthlyBudget)
  loaded.value = true
})

const existing = computed(() => providers.value[0] ?? null)
const keyHint = computed(() => t(`setup.wizard.ai.${form.value.kind === 'anthropic' ? 'keyHintAnthropic' : form.value.kind === 'openAi' ? 'keyHintOpenAi' : 'keyHintCompatible'}`))

/** Adds the provider from the form when there isn't one yet. Null when the form can't be saved. */
async function ensureProvider(): Promise<AiProvider | null> {
  if (existing.value) return existing.value
  errors.value = {}
  if (!form.value.apiKey.trim() && form.value.kind !== 'openAiCompatible') {
    error.value = t('setup.wizard.ai.needKey')
    return null
  }
  try {
    const created = await aiApi.addProvider({
      kind: form.value.kind,
      name: t(`setup.wizard.ai.kinds.${form.value.kind}`),
      endpoint: form.value.endpoint.trim() || null,
      apiKey: form.value.apiKey.trim() || null,
      models: form.value.models.split(',').map((m) => m.trim()).filter(Boolean),
      enabledFeatures: [...aiFeatures],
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

async function saveBudget() {
  const value = budget.value.trim() === '' ? null : Number(budget.value)
  if (settings.value && value !== settings.value.monthlyBudget && (value === null || Number.isFinite(value))) {
    settings.value = await aiApi.saveSettings({ ...settings.value, monthlyBudget: value })
  }
}

async function test() {
  busy.value = true
  error.value = null
  check.value = null
  try {
    const provider = await ensureProvider()
    if (!provider) return
    const result = await aiApi.testProvider(provider.id)
    check.value = { ok: result.ok, text: result.ok ? t('setup.wizard.ai.ok') : t(`setup.wizard.ai.problem.${result.problem ?? 'failed'}`) }
  } catch {
    error.value = t('setup.wizard.failed')
  } finally {
    busy.value = false
  }
}

async function save(): Promise<boolean> {
  error.value = null
  const provider = await ensureProvider()
  if (!provider) return false
  await saveBudget()
  return true
}

defineExpose({ save })
</script>

<template>
  <div class="ai">
    <div>
      <h1 class="h1">{{ t('setup.wizard.ai.title') }}</h1>
      <p class="muted lead">{{ t('setup.wizard.ai.lead') }}</p>
    </div>

    <div v-if="existing" class="existing" data-existing>
      <span class="dot" aria-hidden="true"></span>
      <span>{{ existing.keyHint ? t('setup.wizard.ai.existing', { name: existing.name, hint: existing.keyHint }) : t('setup.wizard.ai.existingNoKey', { name: existing.name }) }}</span>
    </div>
    <template v-else>
      <fieldset class="field">
        <legend>{{ t('setup.wizard.ai.provider') }}</legend>
        <div class="pills">
          <label v-for="k in kinds" :key="k" class="pill" :class="{ on: form.kind === k }"><input v-model="form.kind" type="radio" name="kind" :value="k" />{{ t(`setup.wizard.ai.kinds.${k}`) }}</label>
        </div>
      </fieldset>
      <label class="field">{{ t('setup.wizard.ai.key') }}
        <input v-model="form.apiKey" type="password" name="apiKey" autocomplete="off" dir="ltr" :required="form.kind !== 'openAiCompatible'" />
        <small :class="errors.apiKey ? 'error' : 'muted'">{{ errors.apiKey?.[0] ?? keyHint }}</small>
      </label>
      <label v-if="form.kind === 'openAiCompatible'" class="field">{{ t('setup.wizard.ai.endpoint') }}
        <input v-model="form.endpoint" type="url" dir="ltr" placeholder="http://ollama:11434/v1" />
        <small v-if="errors.endpoint" class="error">{{ errors.endpoint[0] }}</small>
      </label>
      <label v-if="form.kind !== 'anthropic'" class="field">{{ t('setup.wizard.ai.models') }}
        <input v-model="form.models" dir="ltr" :placeholder="form.kind === 'openAi' ? 'gpt-5-mini' : 'llama3.3'" />
        <small :class="errors.models ? 'error' : 'muted'">{{ errors.models?.[0] ?? t('setup.wizard.ai.modelsHint') }}</small>
      </label>
    </template>

    <div class="test">
      <button class="btn" type="button" :disabled="busy || (!existing && !form.apiKey.trim() && form.kind !== 'openAiCompatible')" @click="test">{{ busy ? t('setup.wizard.ai.testing') : t('setup.wizard.ai.test') }}</button>
      <span v-if="check" class="chip" :class="check.ok ? 'ok' : 'warn'" role="status">{{ check.text }}</span>
    </div>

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
.existing { display: flex; align-items: center; gap: 10px; padding-block: 12px; padding-inline: 14px; border-radius: var(--radius); background: var(--ok-bg); color: var(--ok-ink); font-weight: 500; }
.dot { inline-size: 10px; block-size: 10px; border-radius: 50%; background: var(--constant-line); flex: none; }
.test { display: flex; flex-wrap: wrap; gap: 10px; align-items: center; }
.budget { max-inline-size: 220px; }
.info { padding-block: 12px; padding-inline: 14px; border-radius: 10px; background: var(--strict-bg); color: var(--strict-ink); font-size: 13px; }
.s, .error { margin: 0; }
</style>
