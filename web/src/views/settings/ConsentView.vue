<script setup lang="ts">
import { computed, ref } from 'vue'
import { useRoute } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { ApiError } from '../../api/http'
import { loc, sourcesApi } from '../../api/sources'
import ProviderIcon from '../../components/sources/ProviderIcon.vue'
import { providerIcon, useProviders } from '../../composables/useProviders'
import { connectAction } from '../../lib/connections'
import { wizardReturnTo } from '../../lib/setupWizard'
import { currentUser } from '../../session'

/**
 * The per-person consent step (design: Consent) before Kept reads a mailbox or a chat: exactly what is read and
 * stored, what never is, and who sees what. The same step for every source that needs consent (Gmail, Slack,
 * Confluence…), from the provider catalog. ?provider= names the source; ?returnTo= (the setup wizard) is where
 * "Not now" and the provider's callback go back to, when it is one of the paths the server allows.
 */
const { t, locale } = useI18n()
const route = useRoute()
const catalog = useProviders()

const provider = computed(() => (typeof route.query.provider === 'string' ? route.query.provider : 'gmail'))
const info = computed(() => catalog.info(provider.value))
const name = computed(() => (info.value ? loc(info.value.name, locale.value) : catalog.name(provider.value)))
const action = computed(() => (info.value ? connectAction(info.value) : 'none'))
// Only the wizard's Connect step; anything else is Connections (the server checks its own allow-list too).
const returnTo = computed(() => (route.query.returnTo === wizardReturnTo ? wizardReturnTo : null))
const agreed = ref(false)
const busy = ref(false)
const error = ref<string | null>(null)

async function proceed() {
  if (!info.value || !agreed.value) return
  busy.value = true
  error.value = null
  try {
    // ?account= reconnects that Google account; ?another=1 adds another one (Google's account chooser).
    const account = typeof route.query.account === 'string' ? route.query.account : undefined
    const { url } = await sourcesApi.connect(info.value, true, returnTo.value ?? undefined, { account, another: route.query.another === '1' })
    window.location.assign(url)
  } catch (e) {
    error.value = e instanceof ApiError && e.status === 409 ? t('connections.notSetUp') : t('consent.failed')
    busy.value = false
  }
}
</script>

<template>
  <div class="consent-page">
    <div v-if="!info" class="card"><p class="muted">{{ catalog.providers.value.length ? t('consent.unknown') : t('common.loading') }}</p></div>
    <form v-else class="card consent" @submit.prevent="proceed">
      <div class="head">
        <ProviderIcon :icon="providerIcon(info.icon)" :provider="info.provider" />
        <div>
          <h1 class="title">{{ t('consent.heading', { name }) }}</h1>
          <div class="s">{{ t('consent.intro', { org: currentUser?.org.name ?? '', name }) }}</div>
        </div>
      </div>

      <div class="two">
        <div class="box yes">
          <h2>{{ t('consent.reads') }}</h2>
          <ul><li v-for="(r, i) in info.reads" :key="i">{{ loc(r, locale) }}</li></ul>
        </div>
        <div class="box no">
          <h2>{{ t('consent.never') }}</h2>
          <ul><li v-for="(r, i) in info.never" :key="i">{{ loc(r, locale) }}</li></ul>
        </div>
      </div>

      <div>
        <div v-for="(f, i) in info.facts" :key="i" class="kv"><span class="s">{{ loc(f.label, locale) }}</span><span>{{ loc(f.value, locale) }}</span></div>
        <div class="kv"><span class="s">{{ t('consent.managerSees') }}</span><span>{{ t('consent.managerSeesValue') }}</span></div>
        <div class="kv"><span class="s">{{ t('consent.youSee') }}</span><span>{{ t('consent.youSeeValue') }}</span></div>
      </div>

      <p v-if="action === 'unavailable'" class="banner bad">{{ t('connections.appMissing', { app: name }) }}</p>
      <label class="chk"><input v-model="agreed" type="checkbox" />{{ t('consent.agree', { name }) }}</label>
      <p v-if="error" class="error s" role="alert">{{ error }}</p>
      <div class="buttons">
        <RouterLink class="btn" :to="returnTo ?? { name: 'settings-connections' }">{{ t('consent.notNow') }}</RouterLink>
        <button class="btn pri" type="submit" :disabled="!agreed || busy || action !== 'consent'">{{ t('consent.continue', { name }) }}</button>
      </div>
    </form>
  </div>
</template>

<style scoped>
.consent-page { display: flex; justify-content: center; }
.consent { inline-size: 100%; max-inline-size: 720px; box-sizing: border-box; padding: 28px; display: flex; flex-direction: column; gap: 20px; }
.head { display: flex; gap: 14px; align-items: flex-start; }
.title { margin: 0 0 6px; font-size: 24px; letter-spacing: -0.01em; }
.two { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 12px; }
.box { border-radius: var(--radius); padding: 16px; display: flex; flex-direction: column; gap: 8px; }
.box.yes { background: var(--yes-bg); border: 1px solid var(--yes-line); }
.box.no { background: #fafafa; border: 1px solid var(--line); }
.box h2 { margin: 0; font-size: 14px; }
.box ul { margin: 0; padding-inline-start: 18px; display: flex; flex-direction: column; gap: 6px; font-size: 13px; }
.kv > span:last-child { text-align: end; }
.buttons { display: flex; flex-wrap: wrap; gap: 8px; justify-content: flex-end; }
@media (max-width: 720px) {
  .consent { padding: 20px 16px; }
  .two { grid-template-columns: minmax(0, 1fr); }
}
</style>
