<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { isAdmin } from '../../api/auth'
import { currentUser } from '../../session'

/** Settings and its sub-nav: Policies, Clients, Connections, Connect your chatbot, Constants, Targets, AI spend (admin-only ones hidden from others). */
const { t } = useI18n()
const sections = computed(() =>
  [
    { name: 'settings-policies', label: 'settings.policies', admin: true },
    { name: 'settings-clients', label: 'settings.clients', admin: true },
    { name: 'settings-connections', label: 'settings.connections', admin: false },
    { name: 'settings-chatbot', label: 'settings.chatbot', admin: false },
    { name: 'settings-constants', label: 'settings.constants', admin: false },
    { name: 'settings-targets', label: 'settings.targets', admin: true },
    { name: 'settings-ai-spend', label: 'settings.aiSpend', admin: true },
  ].filter((s) => !s.admin || isAdmin(currentUser.value)),
)
</script>

<template>
  <div class="top"><h1 class="h1">{{ t('settings.title') }}</h1></div>
  <nav class="subnav" :aria-label="t('nav.settingsNav')">
    <RouterLink v-for="s in sections" :key="s.name" :to="{ name: s.name }">{{ t(s.label) }}</RouterLink>
  </nav>
  <RouterView />
</template>
