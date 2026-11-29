<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiError } from '../../api/http'
import { mcpApi, type AccessToken, type ConnectedClient, type McpInfo, type TokenScope } from '../../api/mcp'
import Icon from '../../components/Icon.vue'
import { ago } from '../../lib/connections'

/**
 * Connect your chatbot (content from the design's Chat board): Kept's MCP URL, how to add it to Claude Code,
 * claude.ai and other MCP clients, personal access tokens for clients without OAuth, and the chatbots already
 * connected. Each person manages only their own; revoking takes effect on the next call.
 */
const { t, locale } = useI18n()
const info = ref<McpInfo | null>(null)
const tokens = ref<AccessToken[]>([])
const clients = ref<ConnectedClient[]>([])
const now = ref(new Date())
const message = ref<string | null>(null)

async function load() {
  now.value = new Date()
  const [i, tk, cl] = await Promise.all([mcpApi.info().catch(() => null), mcpApi.tokens().catch(() => []), mcpApi.clients().catch(() => [])])
  info.value = i
  tokens.value = tk
  clients.value = cl
  if (i && !scopes.value.length) scopes.value = i.scopes.filter((s) => s !== 'admin')
}
onMounted(load)

const url = computed(() => info.value?.mcpUrl ?? '')
const oauthCommand = computed(() => `claude mcp add --transport http kept ${url.value}`)
const tokenCommand = computed(() => `claude mcp add --transport http kept ${url.value} --header "Authorization: Bearer ${created.value?.token ?? 'kept_pat_…'}"`)

// ---- Tokens ----
const name = ref('')
const scopes = ref<TokenScope[]>([])
const expires = ref<number | null>(90)
const created = ref<{ info: AccessToken; token: string } | null>(null)
const error = ref<string | null>(null)
const busy = ref(false)

async function createToken() {
  if (!name.value.trim()) return
  busy.value = true
  error.value = null
  try {
    created.value = await mcpApi.createToken(name.value.trim(), scopes.value, expires.value)
    name.value = ''
    tokens.value = await mcpApi.tokens()
  } catch (e) {
    error.value = e instanceof ApiError && e.status === 400 ? Object.values(e.fieldErrors)[0]?.[0] ?? t('chatbot.failed') : t('chatbot.failed')
  } finally {
    busy.value = false
  }
}
async function revokeToken(token: AccessToken) {
  if (!window.confirm(t('chatbot.confirmRevoke', { name: token.name }))) return
  await mcpApi.revokeToken(token.id).catch(() => undefined)
  if (created.value?.info.id === token.id) created.value = null
  tokens.value = await mcpApi.tokens()
}
async function revokeClient(client: ConnectedClient) {
  if (!window.confirm(t('chatbot.confirmRevoke', { name: client.name }))) return
  await mcpApi.revokeClient(client.id).catch(() => undefined)
  clients.value = await mcpApi.clients()
}
async function copy(text: string) {
  await navigator.clipboard?.writeText(text).catch(() => undefined)
  message.value = t('chatbot.copied')
}
const date = (iso: string) => new Intl.DateTimeFormat(locale.value, { day: 'numeric', month: 'short', year: 'numeric' }).format(new Date(iso))
</script>

<template>
  <div class="chatbot">
    <p v-if="message" class="banner" role="status">{{ message }}</p>
    <div class="cols">
      <div class="main-col">
        <section class="card block">
          <h2 class="h2">{{ t('chatbot.title') }}</h2>
          <p class="s">{{ t('chatbot.intro') }}</p>
          <div class="code-row">
            <div class="code">{{ url || t('common.loading') }}</div>
            <button class="btn sm" type="button" :disabled="!url" :aria-label="t('chatbot.copy')" :title="t('chatbot.copy')" @click="copy(url)"><Icon name="copy" /></button>
          </div>
          <p v-if="info" class="s">{{ t('chatbot.usage', { calls: info.toolCallsLast30Days }) }}</p>
        </section>

        <section class="card block">
          <p class="ch">{{ t('chatbot.howTitle') }}</p>
          <h3 class="h3">{{ t('chatbot.claudeCode') }}</h3>
          <ol class="steps">
            <li>{{ t('chatbot.claudeCodeStep1') }}<div class="code-row"><div class="code">{{ oauthCommand }}</div><button class="btn sm" type="button" :aria-label="t('chatbot.copy')" @click="copy(oauthCommand)"><Icon name="copy" /></button></div></li>
            <li>{{ t('chatbot.claudeCodeStep2') }}</li>
          </ol>
          <p class="s">{{ t('chatbot.claudeCodeToken') }}</p>
          <div class="code-row"><div class="code">{{ tokenCommand }}</div><button class="btn sm" type="button" :aria-label="t('chatbot.copy')" @click="copy(tokenCommand)"><Icon name="copy" /></button></div>

          <h3 class="h3">{{ t('chatbot.claudeAi') }}</h3>
          <ol class="steps">
            <li>{{ t('chatbot.claudeAiStep1') }}</li>
            <li>{{ t('chatbot.claudeAiStep2') }}</li>
            <li>{{ t('chatbot.claudeAiStep3') }}</li>
          </ol>
          <p class="s">{{ t('chatbot.claudeAiPublic') }}</p>

          <h3 class="h3">{{ t('chatbot.others') }}</h3>
          <p class="s">{{ t('chatbot.othersText') }}</p>
        </section>

        <section class="card block">
          <p class="ch">{{ t('chatbot.connectedTitle') }}</p>
          <p v-if="!clients.length" class="s">{{ t('chatbot.noClients') }}</p>
          <div v-for="c in clients" :key="c.id" class="row-item">
            <div class="grow">
              <div class="t">{{ c.name }}</div>
              <div class="s">{{ c.scopes.map((s) => t(`chatbot.scopes.${s.replace(':', '_')}`)).join(', ') }} · {{ c.lastUsedAt ? t('chatbot.lastUsed', { when: ago(c.lastUsedAt, now, locale) }) : t('chatbot.neverUsed') }}</div>
            </div>
            <button class="btn sm" type="button" @click="revokeClient(c)">{{ t('chatbot.revoke') }}</button>
          </div>
        </section>

        <section class="card block">
          <p class="ch">{{ t('chatbot.tokensTitle') }}</p>
          <p class="s">{{ t('chatbot.tokensIntro') }}</p>
          <div v-if="created" class="banner new-token" role="status">
            <div>{{ t('chatbot.tokenOnce') }}</div>
            <div class="code-row"><div class="code">{{ created.token }}</div><button class="btn sm" type="button" :aria-label="t('chatbot.copy')" @click="copy(created.token)"><Icon name="copy" /></button></div>
          </div>
          <form class="token-form" @submit.prevent="createToken">
            <div class="row">
              <label class="field">{{ t('chatbot.tokenName') }}<input v-model="name" required maxlength="100" :placeholder="t('chatbot.tokenNamePlaceholder')" /></label>
              <label class="field">{{ t('chatbot.expires') }}
                <select v-model="expires">
                  <option :value="30">{{ t('chatbot.days', { n: 30 }) }}</option>
                  <option :value="90">{{ t('chatbot.days', { n: 90 }) }}</option>
                  <option :value="365">{{ t('chatbot.days', { n: 365 }) }}</option>
                  <option :value="null">{{ t('chatbot.never') }}</option>
                </select>
              </label>
            </div>
            <fieldset class="field">
              <legend>{{ t('chatbot.scopesLabel') }}</legend>
              <div class="pills">
                <label v-for="s in info?.scopes ?? []" :key="s" class="chk"><input v-model="scopes" type="checkbox" :value="s" :disabled="s === 'plan:read'" />{{ t(`chatbot.scopes.${s.replace(':', '_')}`) }}</label>
              </div>
            </fieldset>
            <p v-if="error" class="error s" role="alert">{{ error }}</p>
            <div><button class="btn pri" type="submit" :disabled="busy || !name.trim()">{{ t('chatbot.create') }}</button></div>
          </form>
          <div v-for="tk in tokens" :key="tk.id" class="row-item">
            <div class="grow">
              <div class="t">{{ tk.name }} <span class="code inline">{{ tk.prefix }}…</span></div>
              <div class="s">
                {{ tk.scopes.map((s) => t(`chatbot.scopes.${s.replace(':', '_')}`)).join(', ') }} · {{ t('chatbot.created', { date: date(tk.createdAt) }) }}
                · {{ tk.lastUsedAt ? t('chatbot.lastUsed', { when: ago(tk.lastUsedAt, now, locale) }) : t('chatbot.neverUsed') }}
                · {{ tk.expiresAt ? t('chatbot.expiresOn', { date: date(tk.expiresAt) }) : t('chatbot.noExpiry') }}
              </div>
            </div>
            <button class="btn sm" type="button" @click="revokeToken(tk)">{{ t('chatbot.revoke') }}</button>
          </div>
        </section>
      </div>

      <aside class="side">
        <div class="card">
          <p class="ch">{{ t('chatbot.tryTitle') }}</p>
          <ul class="tries">
            <li>{{ t('chatbot.try1') }}</li>
            <li>{{ t('chatbot.try2') }}</li>
            <li>{{ t('chatbot.try3') }}</li>
            <li>{{ t('chatbot.try4') }}</li>
          </ul>
        </div>
        <div class="card">
          <p class="ch">{{ t('chatbot.whyTitle') }}</p>
          <div class="s">{{ t('chatbot.why') }}</div>
        </div>
      </aside>
    </div>
  </div>
</template>

<style scoped>
.cols { display: flex; flex-wrap: wrap; gap: 20px; align-items: flex-start; }
.main-col { flex: 3 1 520px; min-inline-size: 0; display: flex; flex-direction: column; gap: 16px; }
.side { flex: 1 1 260px; min-inline-size: 0; display: flex; flex-direction: column; gap: 12px; }
.block { display: flex; flex-direction: column; gap: 10px; }
.h2 { margin: 0; font-size: 18px; }
.h3 { margin: 8px 0 0; font-size: 14px; }
.s { margin: 0; }
.steps { margin: 0; padding-inline-start: 20px; display: flex; flex-direction: column; gap: 6px; font-size: 13px; }
.code-row { display: flex; gap: 6px; align-items: center; margin-block-start: 4px; }
.code-row .code { flex: 1 1 auto; min-inline-size: 0; }
.code.inline { display: inline; padding: 1px 6px; font-weight: 400; }
.row-item { display: flex; gap: 12px; align-items: center; padding-block: 10px; border-block-start: 1px solid var(--grid); }
.grow { flex: 1 1 auto; min-inline-size: 0; }
.token-form { display: flex; flex-direction: column; gap: 12px; }
.new-token { display: flex; flex-direction: column; gap: 6px; margin: 0; }
.tries { margin: 0; padding-inline-start: 18px; display: flex; flex-direction: column; gap: 8px; font-size: 13px; }
</style>
