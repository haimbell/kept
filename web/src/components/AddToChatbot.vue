<script setup lang="ts">
import { computed, onBeforeUnmount, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { mcpApi, type ConnectedClient } from '../api/mcp'
import { keptDesktop } from '../lib/desktop'
import { claudeCodeCommand, claudeConnectorsUrl, cursorInstallLink, newClient, reachableFromClaudeAi, vscodeInstallLink } from '../lib/chatbotLinks'
import Icon from './Icon.vue'

/**
 * One button per chatbot (My settings → My chatbot, and the setup wizard). Add to Claude copies the address and opens
 * claude.ai's connectors, where it is a paste and Connect; the connector then also shows in the Claude desktop and
 * mobile apps. Cursor and VS Code open their own install prompt. After any of them, Kept watches for the chatbot to
 * sign in and says so, so nobody has to come back and check.
 */
const props = defineProps<{ url: string }>()
const emit = defineEmits<{ connected: [client: ConnectedClient] }>()
const { t } = useI18n()

const claudeOk = computed(() => !props.url || reachableFromClaudeAi(props.url))
const cursor = computed(() => cursorInstallLink(props.url))
const vscode = computed(() => vscodeInstallLink(props.url))
const command = computed(() => claudeCodeCommand(props.url))

const hint = ref<'claude' | 'cursor' | 'vscode' | 'claudeCode' | null>(null)
const connected = ref<ConnectedClient | null>(null)

// ---- Watching for the chatbot to sign in ----
const POLL_MS = 3000
const WATCH_MS = 10 * 60_000
let before: Set<string> | null = null
let timer: ReturnType<typeof setInterval> | null = null
let stopAt = 0
const watching = ref(false)

async function startWatching() {
  connected.value = null
  if (watching.value) return
  watching.value = true
  stopAt = Date.now() + WATCH_MS
  before = new Set((await mcpApi.clients().catch(() => [])).map((c) => c.id))
  timer = setInterval(() => void check(), POLL_MS)
  window.addEventListener('focus', check)
}
async function check() {
  if (!before) return
  if (Date.now() > stopAt) return stopWatching()
  const found = newClient(before, await mcpApi.clients().catch(() => []))
  if (!found) return
  connected.value = found
  stopWatching()
  emit('connected', found)
}
function stopWatching() {
  if (timer) clearInterval(timer)
  timer = null
  window.removeEventListener('focus', check)
  watching.value = false
}
onBeforeUnmount(stopWatching)

async function copy(text: string) {
  await navigator.clipboard?.writeText(text).catch(() => undefined)
}

async function addToClaude() {
  // Open first: a popup must come straight from the click, before any await.
  window.open(claudeConnectorsUrl, '_blank', 'noopener')
  await copy(props.url)
  hint.value = 'claude'
  void startWatching()
}
function opened(which: 'cursor' | 'vscode', e: MouseEvent) {
  // The desktop app's window can't follow a cursor:// or vscode: link itself; a new window goes to the system, which can.
  if (keptDesktop()) {
    e.preventDefault()
    window.open(which === 'cursor' ? cursor.value : vscode.value, '_blank')
  }
  hint.value = which
  void startWatching()
}
async function copyCommand() {
  await copy(command.value)
  hint.value = 'claudeCode'
  void startWatching()
}
</script>

<template>
  <div class="add">
    <div class="buttons">
      <button class="btn pri lg" type="button" :disabled="!url || !claudeOk" data-add="claude" @click="addToClaude"><Icon name="bot" />{{ t('chatbot.add.claude') }}</button>
      <a class="btn lg" :class="{ off: !url }" :href="url ? cursor : undefined" data-add="cursor" @click="opened('cursor', $event)">{{ t('chatbot.add.cursor') }}</a>
      <a class="btn lg" :class="{ off: !url }" :href="url ? vscode : undefined" data-add="vscode" @click="opened('vscode', $event)">{{ t('chatbot.add.vscode') }}</a>
      <button class="btn lg" type="button" :disabled="!url" data-add="claude-code" @click="copyCommand"><Icon name="copy" />{{ t('chatbot.add.claudeCode') }}</button>
    </div>
    <p v-if="!claudeOk" class="s warn">{{ t('chatbot.add.claudeNeedsPublic') }}</p>
    <p v-else class="s">{{ t('chatbot.add.mobile') }}</p>

    <p v-if="connected" class="banner ok" role="status" data-connected><Icon name="check" />{{ t('chatbot.add.connected', { name: connected.name }) }}</p>
    <div v-else-if="hint" class="banner" role="status">
      <div>{{ t(`chatbot.add.hint.${hint}`) }}</div>
      <div v-if="hint === 'claudeCode'" class="code" dir="ltr">{{ command }}</div>
      <div v-if="watching" class="s waiting">{{ t('chatbot.add.waiting') }}</div>
    </div>
  </div>
</template>

<style scoped>
.add { display: flex; flex-direction: column; gap: 10px; }
.buttons { display: flex; flex-wrap: wrap; gap: 8px; }
.buttons .btn { text-decoration: none; }
.btn.off { opacity: 0.6; pointer-events: none; }
.s { margin: 0; }
.warn { color: var(--warn-ink); }
.banner { margin: 0; display: flex; flex-direction: column; gap: 6px; }
.banner.ok { flex-direction: row; align-items: center; gap: 8px; background: var(--ok-bg); color: var(--ok-ink); }
.banner .code { overflow-wrap: anywhere; white-space: normal; }
</style>
