<script setup lang="ts">
import { onBeforeUnmount, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { mcpApi, type AgentSetup } from '../api/mcp'
import Icon from './Icon.vue'

/**
 * Connect Claude Code (My settings → My chatbot): one command that sets a machine up for agent reporting. The command
 * holds only a one-time setup code, so no token lands in shell history; the token is made when the command runs. Kept
 * then watches for it, as AddToChatbot does for a chatbot signing in, and says when the machine is connected.
 */
const emit = defineEmits<{ connected: [] }>()
const { t } = useI18n()

const docsUrl = 'https://github.com/haimbell/kept/blob/main/docs/claude-code-agents.md'
/** The name the server gives the token it makes; how a new one is told from the person's other tokens. */
const tokenName = 'Claude Code agent'

const setup = ref<AgentSetup | null>(null)
const busy = ref(false)
const failed = ref(false)
const copied = ref(false)
const connected = ref(false)

// ---- Watching for the command to run ----
const POLL_MS = 3000
let before: Set<string> | null = null
let timer: ReturnType<typeof setInterval> | null = null

async function get() {
  busy.value = true
  failed.value = false
  copied.value = false
  connected.value = false
  stopWatching()
  try {
    before = new Set((await mcpApi.tokens().catch(() => [])).map((tk) => tk.id))
    setup.value = await mcpApi.agentSetup()
    timer = setInterval(() => void check(), POLL_MS)
  } catch {
    failed.value = true
  } finally {
    busy.value = false
  }
}
async function check() {
  if (!before || !setup.value) return
  if (Date.now() > new Date(setup.value.expiresAt).getTime()) return stopWatching()
  const tokens = await mcpApi.tokens().catch(() => [])
  if (!tokens.some((tk) => tk.name === tokenName && !before!.has(tk.id))) return
  connected.value = true
  setup.value = null
  stopWatching()
  emit('connected')
}
function stopWatching() {
  if (timer) clearInterval(timer)
  timer = null
}
onBeforeUnmount(stopWatching)

async function copy() {
  if (!setup.value) return
  await navigator.clipboard?.writeText(setup.value.command).catch(() => undefined)
  copied.value = true
}
</script>

<template>
  <section class="card block" data-connect-claude-code>
    <p class="ch">{{ t('chatbot.agents.title') }}</p>
    <p class="s">{{ t('chatbot.agents.intro') }} <a :href="docsUrl" target="_blank" rel="noopener">{{ t('chatbot.agents.docs') }}</a></p>

    <p v-if="connected" class="banner ok" role="status" data-agent-connected><Icon name="check" />{{ t('chatbot.agents.connected') }}</p>
    <template v-else-if="setup">
      <p class="s">{{ t('chatbot.agents.run') }}</p>
      <div class="code-row">
        <div class="code" dir="ltr">{{ setup.command }}</div>
        <button class="btn sm" type="button" :aria-label="t('chatbot.copy')" :title="t('chatbot.copy')" @click="copy"><Icon :name="copied ? 'check' : 'copy'" /></button>
      </div>
      <p class="s">{{ t('chatbot.agents.after') }}</p>
      <p class="s waiting">{{ t('chatbot.agents.waiting') }}</p>
    </template>
    <p v-if="failed" class="error s" role="alert">{{ t('chatbot.agents.failed') }}</p>

    <div>
      <button class="btn" :class="{ pri: !setup }" type="button" :disabled="busy" data-agent-setup @click="get">
        {{ setup || connected ? t('chatbot.agents.again') : t('chatbot.agents.button') }}
      </button>
    </div>
  </section>
</template>

<style scoped>
.block { display: flex; flex-direction: column; gap: 10px; }
.s { margin: 0; }
.code-row { display: flex; gap: 6px; align-items: center; }
.code-row .code { flex: 1 1 auto; min-inline-size: 0; overflow-wrap: anywhere; white-space: normal; }
.banner { margin: 0; }
.banner.ok { display: flex; align-items: center; gap: 8px; background: var(--ok-bg); color: var(--ok-ink); }
</style>
