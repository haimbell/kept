<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { attentionApi } from '../api/attention'
import { authApi, isAdmin, isManager } from '../api/auth'
import { currentUser, signedOut } from '../session'
import Icon from './Icon.vue'

/** The design's side nav: the brand, Today, Week, Needs attention (with its count), Team (managers), Settings, and who you are. */
const { t } = useI18n()
const route = useRoute()
const router = useRouter()
const attention = ref(0)

async function refreshCount() {
  attention.value = (await attentionApi.count().catch(() => null))?.total ?? 0
}
onMounted(refreshCount)
// Recount when moving between screens, so the badge follows what people just did.
watch(() => route.fullPath, refreshCount)

const who = computed(() => {
  const user = currentUser.value
  if (!user) return ''
  const first = isAdmin(user) ? t('nav.admin') : (user.teams[0]?.name ?? user.jobRole)
  return [first, user.org.name].filter(Boolean).join(' · ')
})

// The avatar's initials: first letters of the first two words, in any script.
const initials = computed(() =>
  (currentUser.value?.displayName ?? '')
    .split(/\s+/)
    .filter(Boolean)
    .slice(0, 2)
    .map((w) => w.charAt(0).toUpperCase())
    .join(''),
)

async function signOut() {
  await authApi.logout()
  signedOut()
  await router.push({ name: 'login' })
}
</script>

<template>
  <nav class="nav" :aria-label="t('nav.main')">
    <div class="brand">{{ t('app.name') }}</div>
    <RouterLink class="nl" :to="{ name: 'today' }" :class="{ on: route.path.startsWith('/today') }"><Icon name="today" /><span class="label">{{ t('nav.today') }}</span></RouterLink>
    <RouterLink class="nl" :to="{ name: 'week' }"><Icon name="week" /><span class="label">{{ t('nav.week') }}</span></RouterLink>
    <RouterLink class="nl" :to="{ name: 'attention' }">
      <Icon name="attention" /><span class="label">{{ t('nav.attention') }}</span>
      <span v-if="attention > 0" class="badge" :aria-label="t('nav.attentionCount', { n: attention })">{{ attention }}</span>
    </RouterLink>
    <RouterLink v-if="isManager(currentUser)" class="nl" :to="{ name: 'team' }"><Icon name="team" /><span class="label">{{ t('nav.team') }}</span></RouterLink>
    <RouterLink class="nl" :to="{ name: 'settings' }" :class="{ on: route.path.startsWith('/settings') }"><Icon name="settings" /><span class="label">{{ t('nav.settings') }}</span></RouterLink>
    <div class="who">
      <span v-if="initials" class="avatar" aria-hidden="true">{{ initials }}</span>
      <div class="who-text">
        <div class="who-name">{{ currentUser?.displayName }}</div>
        <div class="who-sub">{{ who }}</div>
        <button class="link who-sub" type="button" @click="signOut">{{ t('nav.signOut') }}</button>
      </div>
    </div>
  </nav>
</template>
