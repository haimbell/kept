<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, watch } from 'vue'
import { useRoute } from 'vue-router'
import AppNav from './components/AppNav.vue'
import PushBlocker from './components/PushBlocker.vue'
import SearchPalette from './components/SearchPalette.vue'
import { checkPush, pushState, watchPush } from './composables/usePushGate'
import { paletteOpen } from './lib/palette'
import { currentUser } from './session'

const route = useRoute()

// Push is required: signed in, every page but the bare ones (sign-in, password, setup) waits behind the turn-on page
// until this browser gets Kept's notifications. While that is still being checked, the app shows as usual.
watch(() => currentUser.value?.id, (id) => {
  if (!id) return
  watchPush()
  void checkPush()
}, { immediate: true })
const blocked = computed(() => (currentUser.value && pushState.value !== null && pushState.value !== 'checking' ? pushState.value : null))

// Search is one keystroke away from every page (Ctrl K, or Cmd K on a Mac): the palette opens over the page.
function onKey(e: KeyboardEvent) {
  if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k' && !route.meta.bare && !blocked.value) {
    e.preventDefault()
    paletteOpen.value = !paletteOpen.value
  }
}
const closeSearch = () => (paletteOpen.value = false)
onMounted(() => window.addEventListener('keydown', onKey))
onBeforeUnmount(() => window.removeEventListener('keydown', onKey))
</script>

<template>
  <RouterView v-if="route.meta.bare" />
  <PushBlocker v-else-if="blocked" :state="blocked" />
  <div v-else class="app">
    <AppNav />
    <main class="main"><RouterView /></main>
    <SearchPalette v-if="paletteOpen && route.name !== 'search'" @close="closeSearch" />
  </div>
</template>
