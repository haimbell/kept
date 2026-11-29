<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { allFromEnvironment, appFields, appState, fieldIsSet, hasSaved, type AppField, type ConnectorAppInput, type ConnectorAppView } from '../../api/connectorApps'
import { loc } from '../../api/sources'
import { appProviderName } from '../../lib/gallery'
import Icon from '../Icon.vue'
import AppAssist from './AppAssist.vue'
import ProviderIcon from './ProviderIcon.vue'

/**
 * One OAuth app on Connections (admin): its status, the guided setup (the app's assist: a prefilled manifest link or
 * numbered steps, with every value to paste) or, for an app without one, the redirect URL and short steps, then the
 * form for its keys and a Check that confirms the app is ready. Fields set on the server's
 * environment are shown read-only. Secrets are write-only: the API says only whether one is saved.
 */
const props = defineProps<{
  app: ConnectorAppView
  /** Names of the sources that use it ("Google Calendar, Gmail"). */
  usedBy: string
  busy?: boolean
  errors?: Record<string, string[]>
}>()
const emit = defineEmits<{ save: [input: ConnectorAppInput]; remove: []; copy: [text: string]; check: [] }>()

const { t, tm, rt, locale } = useI18n()

const state = computed(() => appState(props.app))
const fields = computed(() => appFields(props.app))
const envOnly = computed(() => allFromEnvironment(props.app))
const editable = computed(() => fields.value.filter((f) => props.app.sources[f] !== 'environment'))
const fromEnv = computed(() => fields.value.filter((f) => props.app.sources[f] === 'environment'))
const steps = computed(() => {
  const list = tm(`connectorApps.steps.${props.app.key}`) as unknown
  return Array.isArray(list) ? list.map((s) => rt(s)) : []
})
const providerName = computed(() => appProviderName(props.app.key, loc(props.app.name, locale.value)))
const guide = computed(() => `https://github.com/haimbell/kept/blob/main/${props.app.docs}`)

// Open at first when nothing is set up yet and there is something to type.
const open = ref(state.value === 'missing' && !envOnly.value)
const blank = (): Record<AppField, string> => ({ clientId: props.app.sources.clientId === 'database' ? (props.app.clientId ?? '') : '', clientSecret: '', signingSecret: '', botToken: '' })
const form = ref<Record<AppField, string>>(blank())

const isSet = (f: AppField) => fieldIsSet(props.app, f)

function edit() {
  form.value = blank()
  open.value = true
}

function submit() {
  const input: ConnectorAppInput = {}
  for (const f of editable.value) {
    const v = form.value[f].trim()
    if (v) input[f] = v
  }
  emit('save', input)
}

defineExpose({ close: () => (open.value = false) })
</script>

<template>
  <div :id="`connector-app-${app.key}`" class="cn app" :data-app="app.key" :data-state="state">
    <div class="hd">
      <ProviderIcon icon="key" :provider="app.key" />
      <div class="hd-text">
        <div class="t">{{ loc(app.name, locale) }}</div>
        <div class="s">{{ t('connectorApps.for', { names: usedBy }) }}</div>
      </div>
      <span class="chip" :class="{ ok: state === 'ready', warn: state === 'incomplete' }">{{ t(`connectorApps.state.${state}`) }}</span>
    </div>

    <template v-if="app.assist">
      <AppAssist v-if="state !== 'ready' || open" :assist="app.assist" :provider="providerName" @copy="(text) => emit('copy', text)" />
      <details v-else class="how">
        <summary>{{ t('connectorApps.howTo') }}</summary>
        <AppAssist :assist="app.assist" :provider="providerName" @copy="(text) => emit('copy', text)" />
      </details>
      <div class="acts links">
        <a :href="guide" target="_blank" rel="noopener noreferrer">{{ t('connectorApps.guide') }}</a>
      </div>
    </template>
    <template v-else>
    <div class="url">
      <span class="s">{{ t('connectorApps.redirectUri') }}</span>
      <div class="code-row">
        <div class="code" dir="ltr">{{ app.redirectUri }}</div>
        <button class="btn sm" type="button" :aria-label="t('connections.copy')" :title="t('connections.copy')" @click="emit('copy', app.redirectUri)"><Icon name="copy" /></button>
      </div>
    </div>
    <div v-if="app.eventsUrl" class="url">
      <span class="s">{{ t('connectorApps.eventsUrl') }}</span>
      <div class="code-row">
        <div class="code" dir="ltr">{{ app.eventsUrl }}</div>
        <button class="btn sm" type="button" :aria-label="t('connections.copy')" :title="t('connections.copy')" @click="emit('copy', app.eventsUrl)"><Icon name="copy" /></button>
      </div>
    </div>

    <details class="how" :open="state !== 'ready'">
      <summary>{{ t('connectorApps.howTo') }}</summary>
      <ol class="steps">
        <li v-for="(step, i) in steps" :key="i">{{ step }}</li>
      </ol>
      <div class="s">{{ t('connectorApps.scopes') }}</div>
      <ul class="scopes" dir="ltr">
        <li v-for="s in app.scopes" :key="s" class="code">{{ s }}</li>
      </ul>
      <div class="acts links">
        <a :href="app.consoleUrl" target="_blank" rel="noopener noreferrer">{{ t('connectorApps.console') }}</a>
        <a :href="guide" target="_blank" rel="noopener noreferrer">{{ t('connectorApps.guide') }}</a>
      </div>
    </details>
    </template>

    <div v-if="app.bot" class="bot">
      <div class="url">
        <span class="s">{{ t('connectorApps.interactivityUrl') }}</span>
        <div class="code-row">
          <div class="code" dir="ltr">{{ app.bot.interactivityUrl }}</div>
          <button class="btn sm" type="button" :aria-label="t('connections.copy')" :title="t('connections.copy')" @click="emit('copy', app.bot.interactivityUrl)"><Icon name="copy" /></button>
        </div>
      </div>
      <p class="s">{{ t('connectorApps.botLead', { scopes: app.bot.scopes.join(', ') }) }}</p>
      <p v-if="!app.bot.reachable" class="banner warn" role="note">{{ t('connectorApps.botNotReachable', { url: app.bot.publicUrl }) }}</p>
    </div>

    <dl v-if="fromEnv.length" class="env">
      <template v-for="f in fromEnv" :key="f">
        <dt>{{ t(`connectorApps.${f}`) }}</dt>
        <dd><span v-if="f === 'clientId'" class="code" dir="ltr">{{ app.clientId }}</span> <span class="chip">{{ t('connectorApps.setByEnvironment') }}</span></dd>
      </template>
    </dl>
    <p v-if="envOnly" class="s">{{ t('connectorApps.fromEnvironment') }}</p>

    <form v-else-if="open" class="mini" @submit.prevent="submit">
      <label v-for="f in editable" :key="f" class="field">
        {{ t(`connectorApps.${f}`) }}
        <input v-if="f === 'clientId'" v-model="form.clientId" :name="`${app.key}-clientId`" autocomplete="off" dir="ltr" :required="!isSet(f)" />
        <input v-else v-model="form[f]" type="password" :name="`${app.key}-${f}`" autocomplete="new-password" dir="ltr"
          :required="f === 'clientSecret' && !isSet(f)" :placeholder="isSet(f) ? t('connectorApps.keepSecret') : ''" />
        <small v-if="f === 'signingSecret'" class="s">{{ t('connectorApps.signingHint') }}</small>
        <small v-if="f === 'botToken'" class="s">{{ t('connectorApps.botTokenHint') }}</small>
        <small v-if="errors?.[f]" class="error">{{ errors[f]![0] }}</small>
      </label>
      <div class="acts">
        <button v-if="state !== 'missing'" class="btn" type="button" @click="open = false">{{ t('connectorApps.cancel') }}</button>
        <button class="btn pri" type="submit" :disabled="busy">{{ t('connectorApps.save') }}</button>
        <button class="btn" type="button" :disabled="busy" @click="emit('check')">{{ t('connectorApps.check') }}</button>
      </div>
    </form>
    <div v-else class="acts">
      <button class="btn" :class="{ pri: state !== 'ready' }" type="button" @click="edit">{{ state === 'missing' ? t('connectorApps.setUp') : t('connectorApps.change') }}</button>
      <button class="btn" type="button" :disabled="busy" @click="emit('check')">{{ t('connectorApps.check') }}</button>
      <button v-if="hasSaved(app)" class="btn" type="button" :disabled="busy" @click="emit('remove')">{{ t('connectorApps.remove') }}</button>
    </div>
  </div>
</template>

<style scoped>
.cn { background: var(--surface); border: 1px solid var(--line); border-radius: var(--radius); padding: 16px; display: flex; flex-direction: column; gap: 10px; min-inline-size: 0; scroll-margin-block-start: 16px; }
/* Without the cap, the rows grow to the longest URL or scope and run under the next card. */
.cn > * { min-inline-size: 0; max-inline-size: 100%; }
.hd .chip { flex: none; }
.field input { inline-size: 100%; box-sizing: border-box; min-inline-size: 0; }
.hd { display: flex; align-items: center; gap: 12px; }
.hd-text { min-inline-size: 0; flex: 1 1 auto; }
.hd .chip { margin-inline-start: auto; }
.url { display: flex; flex-direction: column; gap: 4px; min-inline-size: 0; }
.code-row { display: flex; gap: 6px; align-items: center; min-inline-size: 0; }
.code-row .code { flex: 1 1 auto; min-inline-size: 0; }
.how summary { cursor: pointer; font-size: 13px; font-weight: 500; }
.steps { margin-block: 8px; padding-inline-start: 20px; display: flex; flex-direction: column; gap: 4px; font-size: 13px; }
.scopes { list-style: none; margin-block: 4px 8px; padding: 0; display: flex; flex-wrap: wrap; gap: 4px; }
.scopes .code { padding-block: 2px; padding-inline: 6px; white-space: normal; overflow-wrap: anywhere; }
.env { display: grid; grid-template-columns: auto 1fr; gap: 6px 10px; margin: 0; font-size: 13px; align-items: center; }
.env dt { color: var(--muted); }
.env dd { margin: 0; min-inline-size: 0; display: flex; flex-wrap: wrap; gap: 6px; align-items: center; }
.env .code { overflow-wrap: anywhere; white-space: normal; }
.acts { display: flex; flex-wrap: wrap; gap: 8px; align-items: center; }
.links { gap: 16px; font-size: 13px; }
.mini { display: flex; flex-direction: column; gap: 10px; }
.error { color: var(--error); }
.bot { display: flex; flex-direction: column; gap: 6px; min-inline-size: 0; }
.bot .s, .bot .banner { margin: 0; }
</style>
