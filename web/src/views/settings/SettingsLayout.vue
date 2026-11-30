<script setup lang="ts">
import { computed, nextTick, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { currentUser } from '../../session'
import { settingsSections } from '../../lib/settingsMenu'

/**
 * Settings, opened from the profile menu (design: D · Today only), in two groups with a tab row each: My settings
 * (hours, constants, connections, chatbot, notifications, language) and, for admins, Admin (policies, clients, connector apps, AI and
 * spend, teams and targets, company week, reminders). The route's meta.group picks the group.
 */
const { t } = useI18n()
const route = useRoute()
const group = computed(() => route.meta.group ?? 'mine')
const sections = computed(() => settingsSections(currentUser.value)[group.value])

// On a phone the tab row is one line that scrolls sideways: keep the open tab in view.
const nav = ref<HTMLElement | null>(null)
watch(() => route.name, () => void nextTick(() => nav.value?.querySelector('.router-link-active')?.scrollIntoView?.({ block: 'nearest', inline: 'nearest' })), { immediate: true })
</script>

<template>
  <div class="top"><h1 class="h1">{{ group === 'admin' ? t('settings.adminTitle') : t('settings.mineTitle') }}</h1></div>
  <nav ref="nav" class="subnav" :aria-label="group === 'admin' ? t('settings.adminNav') : t('settings.mineNav')">
    <RouterLink v-for="s in sections" :key="s.name" :to="{ name: s.name }">{{ t(s.label) }}</RouterLink>
  </nav>
  <!-- Keyed by route name: My connections and Connector apps are one view with two scopes. -->
  <RouterView v-slot="{ Component, route: r }"><component :is="Component" :key="String(r.name)" /></RouterView>
</template>
