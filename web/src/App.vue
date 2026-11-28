<script setup lang="ts">
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { api } from './api'
import { currentUser, signedOut } from './session'

const route = useRoute()
const router = useRouter()
const { t } = useI18n()

async function signOut() {
  await api.logout()
  signedOut()
  await router.push({ name: 'login' })
}
</script>

<template>
  <RouterView v-if="route.meta.bare" />
  <div v-else class="app">
    <nav class="nav" :aria-label="t('app.name')">
      <div class="brand">{{ t('app.name') }}</div>
      <RouterLink class="nav-link" :to="{ name: 'today' }">{{ t('nav.today') }}</RouterLink>
      <div class="who">
        <div class="who-name">{{ currentUser?.displayName }}</div>
        <div>{{ currentUser?.org.name }}</div>
        <button class="link" type="button" @click="signOut">{{ t('nav.signOut') }}</button>
      </div>
    </nav>
    <main class="main"><RouterView /></main>
  </div>
</template>
