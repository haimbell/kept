<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { mcpApi, type McpInfo } from '../../api/mcp'
import Icon from '../Icon.vue'

/**
 * Wizard step "Your chatbot" (optional): Kept's MCP address with copy, and the short how-to for Claude and
 * ChatGPT. Tokens and the list of connected chatbots stay on Settings → Chatbot.
 */
const { t } = useI18n()
const info = ref<McpInfo | null>(null)
const copied = ref(false)

onMounted(async () => {
  info.value = await mcpApi.info().catch(() => null)
})

const url = computed(() => info.value?.mcpUrl ?? '')
const command = computed(() => `claude mcp add --transport http kept ${url.value}`)

async function copy(text: string) {
  await navigator.clipboard?.writeText(text).catch(() => undefined)
  copied.value = true
}

defineExpose({ save: async () => true })
</script>

<template>
  <div class="bot">
    <div>
      <h1 class="h1">{{ t('setup.wizard.chatbot.title') }}</h1>
      <p class="muted lead">{{ t('setup.wizard.chatbot.lead') }}</p>
    </div>
    <div class="code-row">
      <div class="code" dir="ltr" data-mcp-url>{{ url || t('common.loading') }}</div>
      <button class="btn" type="button" :disabled="!url" @click="copy(url)"><Icon name="copy" />{{ t('setup.wizard.chatbot.copy') }}</button>
    </div>
    <p v-if="copied" class="banner" role="status">{{ t('setup.wizard.chatbot.copied') }}</p>

    <div class="how">
      <section class="box claude">
        <h2>{{ t('setup.wizard.chatbot.claude') }}</h2>
        <ol>
          <li>{{ t('setup.wizard.chatbot.claude1') }}</li>
          <li>{{ t('setup.wizard.chatbot.claude2') }}</li>
        </ol>
        <p class="s">{{ t('setup.wizard.chatbot.claudeCode') }}</p>
        <div class="code" dir="ltr">{{ command }}</div>
      </section>
      <section class="box gpt">
        <h2>{{ t('setup.wizard.chatbot.chatgpt') }}</h2>
        <ol>
          <li>{{ t('setup.wizard.chatbot.chatgpt1') }}</li>
          <li>{{ t('setup.wizard.chatbot.chatgpt2') }}</li>
        </ol>
      </section>
    </div>
    <p class="s"><RouterLink :to="{ name: 'settings-chatbot' }">{{ t('setup.wizard.chatbot.more') }}</RouterLink></p>
  </div>
</template>

<style scoped>
.bot { display: flex; flex-direction: column; gap: 18px; }
.lead { margin: 6px 0 0; }
.banner { margin: 0; }
.code-row { display: flex; gap: 8px; align-items: center; }
.code-row .code { flex: 1 1 auto; min-inline-size: 0; overflow-wrap: anywhere; }
.how { display: grid; grid-template-columns: repeat(auto-fit, minmax(240px, 1fr)); gap: 12px; }
.box { border-radius: var(--radius); padding: 16px; display: flex; flex-direction: column; gap: 8px; border-inline-start: 4px solid; }
.box h2 { margin: 0; font-size: 15px; }
.box ol { margin: 0; padding-inline-start: 18px; display: flex; flex-direction: column; gap: 4px; font-size: 13px; }
.box .code { overflow-wrap: anywhere; white-space: normal; }
.box .s { margin: 0; }
.claude { background: var(--risk-bg); border-color: var(--risk); }
.gpt { background: var(--ok-bg); border-color: var(--constant-line); }
</style>
