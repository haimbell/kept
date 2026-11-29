<script setup lang="ts">
import { computed, ref, shallowRef, watch, type Component } from 'vue'
import { useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { isAdmin } from '../api/auth'
import { setupApi, type SetupStep } from '../api/setup'
import { templatesApi } from '../api/templates'
import AiStep from '../components/setup/AiStep.vue'
import ChatbotStep from '../components/setup/ChatbotStep.vue'
import ConnectStep from '../components/setup/ConnectStep.vue'
import StartStep from '../components/setup/StartStep.vue'
import StepIndicator from '../components/setup/StepIndicator.vue'
import WeekStep from '../components/setup/WeekStep.vue'
import { isStep, nextStep, previousStep, setupUnfinished, stepsFor } from '../lib/setupWizard'
import { currentUser, setupProgressed } from '../session'

/**
 * The setup wizard after the account (design: Setup): Your team & week → Connect → AI → Chatbot → Start, with the
 * coloured step indicator, Back, Skip for now and Continue. The step is saved on the server as the person moves,
 * so a refresh (or an OAuth round trip) resumes here. Admins get every step; invited members the short version.
 */
const props = defineProps<{ step: string }>()
const { t } = useI18n()
const router = useRouter()

const admin = computed(() => isAdmin(currentUser.value))
const steps = computed(() => stepsFor(currentUser.value))
const current = computed<SetupStep>(() => (isStep(props.step) && steps.value.includes(props.step) ? props.step : steps.value[0]!))
const template = computed(() => currentUser.value?.setup?.template ?? null)
const teamName = ref<string | null>(null)

const views: Record<SetupStep, Component> = { week: WeekStep, connect: ConnectStep, ai: AiStep, chatbot: ChatbotStep, start: StartStep }
const view = computed(() => views[current.value])
const stepRef = shallowRef<{ save?: () => Promise<boolean>; template?: () => string | null } | null>(null)
const busy = ref(false)
const failed = ref(false)

const next = computed(() => nextStep(steps.value, current.value))
const previous = computed(() => previousStep(steps.value, current.value))

async function remember(body: { step?: SetupStep; template?: string; done?: boolean }) {
  const progress = await setupApi.saveProgress(body).catch(() => null)
  if (progress) setupProgressed(progress)
}

// Keep the server's step in line with the screen while the wizard is unfinished, so a refresh resumes here.
watch(current, (step) => {
  if (setupUnfinished(currentUser.value) && currentUser.value?.setup?.step !== step) void remember({ step })
}, { immediate: true })

// The team's name for the Connect step's lead ("The most useful sources for Support first").
watch(template, async (key) => {
  teamName.value = null
  if (!key || !admin.value) return
  const list = await templatesApi.list().catch(() => null)
  teamName.value = list?.teams.find((x) => x.key === key)?.name ?? null
}, { immediate: true })

const go = (step: SetupStep) => router.push({ name: 'setup-step', params: { step } })

async function proceed() {
  if (!next.value) return
  busy.value = true
  failed.value = false
  try {
    if (stepRef.value?.save && !(await stepRef.value.save())) return
    const chosen = stepRef.value?.template?.() ?? undefined
    await remember({ step: next.value, ...(chosen ? { template: chosen } : {}) })
    await go(next.value)
  } catch {
    failed.value = true
  } finally {
    busy.value = false
  }
}

const skip = () => next.value && go(next.value)
const back = () => previous.value && go(previous.value)

/** Finished, or the whole wizard skipped: the app stops sending them here. */
async function finish() {
  await remember({ step: current.value, done: true })
  await router.push({ name: 'today' })
}
</script>

<template>
  <div class="page wizard">
    <div class="top-row">
      <div class="brand">{{ t('app.name') }}</div>
      <div v-if="current !== 'start'" class="exits">
        <RouterLink :to="{ name: 'today' }">{{ t('setup.wizard.later') }}</RouterLink>
        <button class="link" type="button" @click="finish">{{ t('setup.wizard.skipAll') }}</button>
      </div>
    </div>
    <StepIndicator :steps="['account', ...steps]" :current="current" :member="!admin" />

    <div class="card wcard" :data-step="current">
      <component :is="view" :key="current" ref="stepRef" :admin="admin" :template="template" :team-name="teamName" @finish="finish" />

      <p v-if="failed" class="error" role="alert">{{ t('setup.wizard.failed') }}</p>
      <p v-if="current !== 'chatbot' && current !== 'start'" class="s talk">
        {{ t('setup.wizard.talk') }} <RouterLink :to="{ name: 'setup-step', params: { step: 'chatbot' } }">{{ t('setup.wizard.talkLink') }}</RouterLink>
      </p>

      <div v-if="current !== 'start'" class="foot">
        <button v-if="previous" class="btn" type="button" :disabled="busy" @click="back">{{ t('setup.wizard.back') }}</button>
        <span class="spacer"></span>
        <button class="btn ghost" type="button" :disabled="busy" @click="skip">{{ t('setup.wizard.skip') }}</button>
        <button class="btn pri" type="button" :disabled="busy" @click="proceed">{{ busy ? t('setup.wizard.saving') : t('setup.wizard.continue') }}</button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.top-row { inline-size: 100%; max-inline-size: 760px; display: flex; align-items: baseline; gap: 16px; margin-block-end: 8px; }
.top-row .brand { padding-inline: 0; }
.exits { margin-inline-start: auto; display: flex; gap: 16px; font-size: 13px; }
.exits .link { margin: 0; }
.wcard { inline-size: 100%; max-inline-size: 760px; box-sizing: border-box; padding: 32px; border-radius: 16px; display: flex; flex-direction: column; gap: 22px; border-block-start: 4px solid var(--accent); }
.wcard[data-step='connect'] { border-block-start-color: var(--client-line); }
.wcard[data-step='ai'] { border-block-start-color: var(--strict-ink); }
.wcard[data-step='chatbot'] { border-block-start-color: var(--risk); }
.wcard[data-step='start'] { border-block-start-color: var(--constant-line); }
.talk { margin: 0; }
.foot { display: flex; flex-wrap: wrap; gap: 8px; align-items: center; }
.ghost { border-color: transparent; background: none; color: var(--muted); }
@media (max-width: 640px) {
  .wcard { padding: 20px; }
}
</style>
