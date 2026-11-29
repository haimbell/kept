<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { aiApi, aiFeatures, type AiKeyStatus, type AiProvider, type AiSettings, type AiSpend, type ModelPrice, type SpendRow } from '../../api/ai'
import { ApiError } from '../../api/http'
import ModelCheck from '../../components/ai/ModelCheck.vue'
import ModelPriceForm from '../../components/ai/ModelPriceForm.vue'
import { priceFor } from '../../lib/aiPrices'
import { aiPresets, defaultFeatures, preset, presetOf, type AiPresetId } from '../../lib/aiPresets'

/**
 * AI spend (design: AiSpend): the last 30 days against the monthly budget, spend by week, by feature (intake
 * included), by person and by model; the providers (bring your own key) and the budget rules. Every AI call is
 * recorded, so these are real numbers, not estimates; only the chatbot load is estimated. A model nothing prices
 * counts 0, so it's called out at the top with a field to price it; each provider's prices can be overridden.
 */
const { t, locale } = useI18n()
const spend = ref<AiSpend | null>(null)
const providers = ref<AiProvider[]>([])
const settings = ref<AiSettings | null>(null)
const defaults = ref<ModelPrice[]>([])
const message = ref<{ text: string; bad: boolean } | null>(null)
const tab = ref<'feature' | 'user' | 'model'>('feature')

async function load() {
  const [s, p, st, d] = await Promise.all([aiApi.spend(30), aiApi.providers(), aiApi.settings(), aiApi.prices().catch(() => [])])
  defaults.value = d
  spend.value = s
  providers.value = p
  settings.value = st
  budgetText.value = st.monthlyBudget?.toString() ?? ''
  perUserText.value = st.perUserMonthlyBudget?.toString() ?? ''
}
onMounted(() => load().catch(() => (message.value = { text: t('aiSpend.loadFailed'), bad: true })))

const money = (n: number) => new Intl.NumberFormat(locale.value, { style: 'currency', currency: 'USD', maximumFractionDigits: 2 }).format(n)
const whole = (n: number) => new Intl.NumberFormat(locale.value, { style: 'currency', currency: 'USD', maximumFractionDigits: 0 }).format(n)
const count = (n: number) => new Intl.NumberFormat(locale.value).format(n)
const compact = (n: number) => new Intl.NumberFormat(locale.value, { notation: 'compact', maximumFractionDigits: 1 }).format(n)

const budgetPct = computed(() => (spend.value?.monthlyBudget ? Math.min(100, Math.round((spend.value.monthSpent / spend.value.monthlyBudget) * 100)) : null))
const weekMax = computed(() => Math.max(...(spend.value?.byWeek.map((w) => w.cost) ?? [0]), 0.0001))
const weekLabel = (iso: string) => new Intl.DateTimeFormat(locale.value, { day: 'numeric', month: 'short', timeZone: 'UTC' }).format(new Date(`${iso}T00:00:00Z`))

/** By feature lists every feature, intake first, so a feature with no spend yet still shows (at zero). */
const featureRows = computed<SpendRow[]>(() => {
  const rows = spend.value?.byFeature ?? []
  const known = aiFeatures.map((f) => rows.find((r) => r.key === f) ?? { key: f, label: f, cost: 0, calls: 0 })
  return [...known, ...rows.filter((r) => !(aiFeatures as readonly string[]).includes(r.key))].sort((a, b) => b.cost - a.cost)
})
const rows = computed<SpendRow[]>(() => (tab.value === 'feature' ? featureRows.value : tab.value === 'user' ? spend.value?.byUser ?? [] : spend.value?.byModel ?? []))
const rowMax = computed(() => Math.max(...rows.value.map((r) => r.cost), 0.0001))
const rowLabel = (r: SpendRow) =>
  tab.value === 'feature' ? t(`aiSpend.features.${r.key}`, r.key) : tab.value === 'user' ? r.label || t('aiSpend.system') : r.label

// ---- Providers ----
// Presets as in the wizard: Grok and Gemini are OpenAI-compatible with the endpoint filled in. The default model is
// picked after "Test key" on the provider's row (ModelCheck), which opens by itself for a provider just added.
const adding = ref(false)
const blankForm = () => ({ preset: 'anthropic' as AiPresetId, name: t('aiProviders.presets.anthropic'), endpoint: '', apiKey: '', features: defaultFeatures() })
const form = ref(blankForm())
const formErrors = ref<Record<string, string[]>>({})
const formPreset = computed(() => preset(form.value.preset))
const checking = ref<string | null>(null)
const presetNames = computed(() => aiPresets.map((p) => t(`aiProviders.presets.${p.id}`)))
watch(() => form.value.preset, (id) => {
  const p = preset(id)
  // Follow the preset unless the admin has typed their own name or endpoint.
  if (!form.value.name.trim() || presetNames.value.includes(form.value.name)) form.value.name = t(`aiProviders.presets.${id}`)
  if (!form.value.endpoint.trim() || aiPresets.some((x) => x.endpoint === form.value.endpoint)) form.value.endpoint = p.endpoint ?? ''
})
async function addProvider() {
  formErrors.value = {}
  try {
    const created = await aiApi.addProvider({
      kind: formPreset.value.kind,
      name: form.value.name.trim(),
      endpoint: form.value.endpoint.trim() || null,
      apiKey: form.value.apiKey.trim() || null,
      models: [],
      enabledFeatures: form.value.features,
    })
    adding.value = false
    form.value = blankForm()
    providers.value = await aiApi.providers()
    checking.value = created.id
  } catch (e) {
    if (e instanceof ApiError && e.status === 400) formErrors.value = e.fieldErrors
    else message.value = { text: t('aiSpend.saveFailed'), bad: true }
  }
}
function modelSaved(p: AiProvider) {
  providers.value = providers.value.map((x) => (x.id === p.id ? p : x))
}
const statusChip: Record<AiKeyStatus, string> = { ok: 'ok', untested: '', rejected: 'danger', unreachable: 'warn', failed: 'warn' }

// ---- Prices ----
// The models a provider is set up with, plus any it has a price for; each with the price it's metered at.
const pricing = ref<string | null>(null)
const priceRows = (p: AiProvider) =>
  [...new Set([...p.models, ...p.prices.map((x) => x.model)])].map((model) => ({ model, ...priceFor(p, model, defaults.value) }))
const perMillion = (n: number) => new Intl.NumberFormat(locale.value, { style: 'currency', currency: 'USD', maximumFractionDigits: 4 }).format(n)
async function priced(p: AiProvider) {
  modelSaved(p)
  spend.value = await aiApi.spend(30).catch(() => spend.value)
}
async function removePrice(p: AiProvider, model: string) {
  await priced(await aiApi.removePrice(p.id, model))
}
async function toggle(p: AiProvider) {
  await aiApi.updateProvider(p.id, { kind: p.kind, name: p.name, endpoint: p.endpoint, models: p.models, enabledFeatures: p.enabledFeatures, prices: p.prices, enabled: !p.enabled })
  providers.value = await aiApi.providers()
}
async function removeProvider(p: AiProvider) {
  if (!window.confirm(t('aiSpend.confirmRemove', { name: p.name }))) return
  await aiApi.removeProvider(p.id)
  providers.value = await aiApi.providers()
}

// ---- Budget rules ----
const budgetText = ref('')
const perUserText = ref('')
const number = (s: string) => (s.trim() === '' ? null : Number(s))
async function saveSettings() {
  if (!settings.value) return
  try {
    settings.value = await aiApi.saveSettings({ ...settings.value, monthlyBudget: number(budgetText.value), perUserMonthlyBudget: number(perUserText.value) })
    spend.value = await aiApi.spend(30)
    message.value = { text: t('aiSpend.saved'), bad: false }
  } catch {
    message.value = { text: t('aiSpend.saveFailed'), bad: true }
  }
}
async function dismiss(id: string) {
  await aiApi.dismissAlert(id)
  spend.value = await aiApi.spend(30)
}
</script>

<template>
  <p v-if="message" class="banner" :class="{ bad: message.bad }" role="status">{{ message.text }}</p>
  <p v-for="a in spend?.alerts ?? []" :key="a.id" class="banner bad alert">
    <span>{{ a.userName ? t('aiSpend.alertPerson', { name: a.userName, pct: a.percent, spent: money(a.spent), budget: money(a.budget) }) : t('aiSpend.alertOrg', { pct: a.percent, spent: money(a.spent), budget: money(a.budget) }) }}</span>
    <button class="link" type="button" @click="dismiss(a.id)">{{ t('aiSpend.dismiss') }}</button>
  </p>

  <template v-if="spend">
    <section v-if="spend.unpriced.length" class="banner warn unpriced" role="alert" :aria-label="t('aiPrices.unpricedTitle')" data-unpriced>
      <p class="t">{{ t('aiPrices.unpricedTitle') }}</p>
      <p class="u-lead">{{ t('aiPrices.noPriceDetail') }}</p>
      <div v-for="u in spend.unpriced" :key="`${u.providerId}:${u.model}`" class="u-row">
        <span><b dir="ltr">{{ u.model }}</b> · {{ u.providerName }}<template v-if="u.calls"> · {{ t('aiPrices.uncounted', { calls: count(u.calls), tokens: compact(u.tokens) }) }}</template></span>
        <ModelPriceForm :provider-id="u.providerId" :model="u.model" @saved="priced" />
      </div>
    </section>

    <div class="stats">
      <div class="card stat">
        <span class="s">{{ t('aiSpend.last30') }}</span><span class="v">{{ money(spend.total) }}</span>
        <template v-if="spend.monthlyBudget && budgetPct !== null">
          <div class="bar" role="progressbar" :aria-valuenow="budgetPct" aria-valuemin="0" aria-valuemax="100"><span :style="{ inlineSize: `${budgetPct}%` }"></span></div>
          <span class="s">{{ t('aiSpend.ofBudget', { pct: budgetPct, budget: whole(spend.monthlyBudget) }) }}</span>
        </template>
        <span v-else class="s">{{ t('aiSpend.noBudget') }}</span>
      </div>
      <div class="card stat"><span class="s">{{ t('aiSpend.perPerson') }}</span><span class="v">{{ money(spend.perActivePerson) }}</span><span class="s">{{ t('aiSpend.people', { n: spend.activePeople }) }}</span></div>
      <div class="card stat"><span class="s">{{ t('aiSpend.calls') }}</span><span class="v">{{ count(spend.calls) }}</span><span class="s">{{ t('aiSpend.everyCall') }}</span></div>
      <div class="card stat"><span class="s">{{ t('aiSpend.chatbotLoad') }}</span><span class="v">{{ t('aiSpend.tokens', { n: compact(spend.chatbotTokens) }) }}</span><span class="s">{{ t('aiSpend.chatbotNote', { calls: count(spend.chatbotCalls) }) }}</span></div>
    </div>

    <div class="sections">
      <section class="card sect" :aria-label="t('aiSpend.byWeek')">
        <p class="ch">{{ t('aiSpend.byWeek') }}</p>
        <div class="cols">
          <div v-for="w in spend.byWeek" :key="w.weekStart" class="col">
            <span class="v">{{ whole(w.cost) }}</span>
            <div class="b" :class="{ part: w.partial }" :style="{ blockSize: `${Math.max(2, (w.cost / weekMax) * 100)}%` }"></div>
          </div>
        </div>
        <div class="xl"><span v-for="w in spend.byWeek" :key="w.weekStart">{{ w.partial ? t('aiSpend.soFar', { week: weekLabel(w.weekStart) }) : weekLabel(w.weekStart) }}</span></div>
      </section>

      <section class="card sect" :aria-label="t('aiSpend.usage')">
        <div class="sect-head">
          <p class="ch">{{ t('aiSpend.usage') }}</p>
          <div class="seg" role="group" :aria-label="t('aiSpend.usageBy')">
            <button v-for="k in (['feature', 'user', 'model'] as const)" :key="k" type="button" :class="{ on: tab === k }" :aria-pressed="tab === k" @click="tab = k">{{ t(`aiSpend.by.${k}`) }}</button>
          </div>
        </div>
        <p v-if="!rows.length" class="s">{{ t('aiSpend.nothingYet') }}</p>
        <div v-for="r in rows" :key="r.key || 'system'" class="hb">
          <span class="lbl">{{ rowLabel(r) }}</span>
          <div class="tr"><span :style="{ inlineSize: `${(r.cost / rowMax) * 100}%` }"></span></div>
          <span class="n">{{ money(r.cost) }}</span>
          <span class="c s">{{ t('aiSpend.callsN', { n: count(r.calls) }) }}</span>
        </div>
      </section>

      <section class="card sect" :aria-label="t('aiSpend.providers')">
        <p class="ch">{{ t('aiSpend.providers') }}</p>
        <p v-if="!providers.length" class="s">{{ t('aiSpend.noProviders') }}</p>
        <div v-for="p in providers" :key="p.id" class="prov">
          <div class="kv">
            <span><b>{{ p.name }}</b> · {{ t(`aiProviders.presets.${presetOf(p)}`) }}<template v-if="p.keyHint"> · {{ t('aiSpend.keyEnding', { hint: p.keyHint }) }}</template><template v-if="p.models.length"> · <span dir="ltr">{{ p.models.join(', ') }}</span></template><template v-else> · <span class="warn-text">{{ t('aiSpend.noModel') }}</span></template></span>
            <span class="prov-acts">
              <span class="chip" :class="statusChip[p.keyStatus]" :data-key-status="p.keyStatus">{{ t(`aiProviders.status.${p.keyStatus}`) }}</span>
              <button class="link" type="button" :aria-expanded="checking === p.id" @click="checking = checking === p.id ? null : p.id">{{ t('aiSpend.model') }}</button>
              <button class="link" type="button" :aria-expanded="pricing === p.id" @click="pricing = pricing === p.id ? null : p.id">{{ t('aiPrices.prices') }}</button>
              <button class="chip" :class="{ ok: p.enabled }" type="button" :aria-pressed="p.enabled" @click="toggle(p)">{{ p.enabled ? t('aiSpend.on') : t('aiSpend.off') }}</button>
              <button class="link" type="button" @click="removeProvider(p)">{{ t('aiSpend.remove') }}</button>
            </span>
          </div>
          <ModelCheck v-if="checking === p.id || p.keyStatus === 'rejected'" :provider="p" context="settings" @saved="modelSaved" />
          <div v-if="pricing === p.id" class="prices">
            <p class="s">{{ t('aiPrices.lead') }}</p>
            <p v-if="!priceRows(p).length" class="s">{{ t('aiPrices.noModels') }}</p>
            <div v-for="r in priceRows(p)" :key="r.model" class="price-row">
              <span class="pm"><b dir="ltr">{{ r.model }}</b>
                <template v-if="r.price"> · {{ t('aiPrices.inOut', { input: perMillion(r.price.inputPerMillion), output: perMillion(r.price.outputPerMillion) }) }} · <span class="s">{{ t(`aiPrices.source.${r.source}`) }}</span></template>
                <span v-else class="chip warn">{{ t('aiPrices.notSet') }}</span>
                <button v-if="r.source === 'yours'" class="link" type="button" @click="removePrice(p, r.model)">{{ t('aiPrices.useKept') }}</button>
              </span>
              <ModelPriceForm :key="`${r.model}:${r.price?.inputPerMillion}:${r.price?.outputPerMillion}`" :provider-id="p.id" :model="r.model" :current="r.price" @saved="priced" />
            </div>
          </div>
        </div>
        <form v-if="adding" class="prov-form" @submit.prevent="addProvider">
          <div class="row">
            <label class="field">{{ t('aiSpend.kind') }}
              <select v-model="form.preset" name="preset"><option v-for="p in aiPresets" :key="p.id" :value="p.id">{{ t(`aiProviders.presets.${p.id}`) }}</option></select>
            </label>
            <label class="field">{{ t('aiSpend.providerName') }}<input v-model="form.name" required maxlength="200" /><small v-if="formErrors.name" class="error">{{ formErrors.name[0] }}</small></label>
          </div>
          <div class="row">
            <label class="field">{{ t('aiSpend.endpoint') }}<input v-model="form.endpoint" type="url" dir="ltr" :required="formPreset.kind === 'openAiCompatible'" :placeholder="formPreset.id === 'openAiCompatible' ? 'http://ollama:11434/v1' : ''" /><small v-if="formErrors.endpoint" class="error">{{ formErrors.endpoint[0] }}</small></label>
            <label class="field">{{ t('aiSpend.apiKey') }}<input v-model="form.apiKey" type="password" autocomplete="off" dir="ltr" :required="formPreset.needsKey" />
              <small class="muted">{{ t(`aiProviders.keyHint.${formPreset.id}`) }}<template v-if="formPreset.keyUrl"> <a :href="formPreset.keyUrl" target="_blank" rel="noopener noreferrer">{{ t(`aiProviders.keyLink.${formPreset.id}`) }}</a></template></small>
            </label>
          </div>
          <fieldset class="field">
            <legend>{{ t('aiSpend.featuresLabel') }}</legend>
            <div class="pills"><label v-for="f in aiFeatures" :key="f" class="chk"><input v-model="form.features" type="checkbox" :value="f" />{{ t(`aiSpend.features.${f}`) }}</label></div>
            <small class="muted">{{ t('aiSpend.embeddingHint') }}</small>
          </fieldset>
          <div class="row-btns"><button class="btn" type="button" @click="adding = false">{{ t('aiSpend.cancel') }}</button><button class="btn pri" type="submit">{{ t('aiSpend.add') }}</button></div>
        </form>
        <div v-else class="row-btns"><button class="btn" type="button" @click="adding = true">{{ t('aiSpend.addProvider') }}</button></div>
      </section>

      <section v-if="settings" class="card sect" :aria-label="t('aiSpend.rules')">
        <p class="ch">{{ t('aiSpend.rules') }}</p>
        <form class="rules" @submit.prevent="saveSettings">
          <div class="row">
            <label class="field">{{ t('aiSpend.monthly') }}<input v-model="budgetText" type="number" min="0" step="1" inputmode="decimal" :placeholder="t('aiSpend.noLimit')" /></label>
            <label class="field">{{ t('aiSpend.perUser') }}<input v-model="perUserText" type="number" min="0" step="1" inputmode="decimal" :placeholder="t('aiSpend.noLimit')" /></label>
          </div>
          <div class="row">
            <label class="field">{{ t('aiSpend.alertAt') }}<input v-model.number="settings.alertPercent" type="number" min="1" max="99" /></label>
            <label class="field">{{ t('aiSpend.atLimit') }}
              <select v-model="settings.atLimit"><option v-for="a in (['notifyOnly', 'cheaperModel', 'pauseNonEssential'] as const)" :key="a" :value="a">{{ t(`aiSpend.actions.${a}`) }}</option></select>
            </label>
          </div>
          <label class="chk"><input v-model="settings.keepTextOutOfPrompts" type="checkbox" />{{ t('aiSpend.keepText') }}</label>
          <div class="kv"><span class="s">{{ t('aiSpend.at', { pct: settings.alertPercent }) }}</span><span>{{ t('aiSpend.alertAdmins') }}</span></div>
          <div class="kv"><span class="s">{{ t('aiSpend.at', { pct: 100 }) }}</span><span>{{ t(`aiSpend.actionsLong.${settings.atLimit}`) }}</span></div>
          <div class="row-btns"><button class="btn pri" type="submit">{{ t('aiSpend.save') }}</button></div>
        </form>
      </section>
    </div>
  </template>
  <p v-else-if="!message" class="muted">{{ t('common.loading') }}</p>
</template>

<style scoped>
.alert { display: flex; gap: 12px; align-items: center; justify-content: space-between; }
.alert .link { margin: 0; }
.stats { display: flex; flex-wrap: wrap; gap: 16px; margin-block-end: 16px; }
.stat { flex: 1 1 200px; display: flex; flex-direction: column; gap: 4px; }
.stat .v { font-size: 26px; font-weight: 700; letter-spacing: -0.02em; }
.bar { block-size: 8px; border-radius: 4px; background: var(--line-soft); overflow: hidden; }
.bar span { display: block; block-size: 100%; background: var(--accent); }
.sections { display: flex; flex-wrap: wrap; gap: 16px; align-items: flex-start; }
.sect { flex: 1 1 420px; min-inline-size: 0; display: flex; flex-direction: column; gap: 6px; }
.sect-head { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; justify-content: space-between; margin-block-end: 8px; }
.sect-head .ch { margin: 0; }
.cols { display: flex; align-items: flex-end; gap: 16px; block-size: 160px; padding-inline: 4px; border-block-end: 1px solid var(--line); }
.col { flex: 1 1 0; display: flex; flex-direction: column; align-items: center; gap: 6px; justify-content: flex-end; block-size: 100%; }
.col .b { inline-size: 100%; max-inline-size: 56px; background: var(--accent); border-start-start-radius: 4px; border-start-end-radius: 4px; }
.col .b.part { background: repeating-linear-gradient(135deg, var(--accent-mid) 0 4px, var(--focus) 4px 8px); }
.col .v { font-size: 12px; font-weight: 600; }
.xl { display: flex; gap: 16px; padding: 6px 4px 0; }
.xl span { flex: 1 1 0; text-align: center; font-size: 12px; color: var(--muted); }
.hb { display: grid; grid-template-columns: 160px minmax(0, 1fr) 72px 72px; align-items: center; gap: 12px; padding-block: 6px; font-size: 13px; }
.lbl { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.tr { block-size: 10px; border-radius: 5px; background: var(--line-soft); overflow: hidden; }
.tr span { display: block; block-size: 100%; background: var(--accent); border-radius: 5px; }
.n { text-align: end; font-variant-numeric: tabular-nums; }
.c { text-align: end; }
.prov { display: flex; flex-direction: column; gap: 8px; }
.unpriced { display: flex; flex-direction: column; gap: 8px; font-size: 13px; }
.unpriced p { margin: 0; }
.u-row, .price-row { display: flex; flex-wrap: wrap; gap: 8px 16px; align-items: flex-end; justify-content: space-between; }
.u-row + .u-row, .price-row + .price-row { border-block-start: 1px solid var(--line-soft); padding-block-start: 8px; }
.prices { display: flex; flex-direction: column; gap: 8px; padding-block: 8px; font-size: 13px; }
.prices .s { margin: 0; }
.pm { display: inline-flex; flex-wrap: wrap; gap: 6px; align-items: center; }
.pm .link { margin: 0; }
.warn-text { color: var(--warn-ink); }
.prov-acts { display: inline-flex; flex-wrap: wrap; gap: 10px; align-items: center; }
.prov-acts .link { margin: 0; }
button.chip { border: 0; cursor: pointer; font: inherit; font-size: 12px; font-weight: 500; }
.prov-form, .rules { display: flex; flex-direction: column; gap: 12px; margin-block-start: 8px; }
.row-btns { display: flex; flex-wrap: wrap; gap: 8px; margin-block-start: 8px; }
@media (max-width: 720px) {
  .hb { grid-template-columns: minmax(0, 1fr) 72px; }
  .hb .tr { grid-column: 1 / -1; grid-row: 2; }
  .hb .c { display: none; }
  .cols { gap: 8px; }
  .xl { gap: 8px; }
}
</style>
