<script setup lang="ts">
import { computed, ref } from 'vue'
import { useRoute } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { isManager } from '../api/auth'
import { paletteOpen, paletteQuery } from '../lib/palette'
import { currentUser } from '../session'
import Icon from './Icon.vue'
import ProfileMenu from './ProfileMenu.vue'

/**
 * The design's top bar: the brand, Today, All work (every task by status) and (managers) Team, then search and the avatar's profile
 * menu, where settings live. Typing in the search box opens the search palette (as Ctrl K does) with what was typed;
 * at phone width the box becomes an icon button.
 */
const { t } = useI18n()
const route = useRoute()
const box = ref('')
const onToday = computed(() => route.path.startsWith('/today'))
const onWork = computed(() => route.path.startsWith('/work'))
const onTeam = computed(() => route.path.startsWith('/team'))

function openSearch() {
  paletteQuery.value = box.value
  box.value = ''
  paletteOpen.value = true
}
</script>

<template>
  <header class="topbar">
    <RouterLink class="brand" :to="{ name: 'today' }">{{ t('app.name') }}</RouterLink>
    <nav class="bar-nav" :aria-label="t('nav.main')">
      <RouterLink :to="{ name: 'today' }" :class="{ on: onToday }" :aria-current="onToday ? 'page' : undefined">{{ t('nav.today') }}</RouterLink>
      <RouterLink :to="{ name: 'work' }" :class="{ on: onWork }" :aria-current="onWork ? 'page' : undefined">{{ t('nav.work') }}</RouterLink>
      <RouterLink v-if="isManager(currentUser)" :to="{ name: 'team' }" :class="{ on: onTeam }" :aria-current="onTeam ? 'page' : undefined">{{ t('nav.team') }}</RouterLink>
    </nav>
    <div class="bar-end">
      <label class="bar-search">
        <Icon name="search" />
        <input v-model="box" type="search" :placeholder="t('nav.searchPlaceholder')" :aria-label="t('common.search')" :aria-keyshortcuts="'Control+K'"
          @input="openSearch" @keydown.enter.prevent="openSearch" />
      </label>
      <button class="bar-icon" type="button" :aria-label="t('common.search')" :title="t('common.search')" @click="openSearch"><Icon name="search" /></button>
      <ProfileMenu />
    </div>
  </header>
</template>
