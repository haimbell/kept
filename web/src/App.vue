<script setup lang="ts">
import { onBeforeUnmount, onMounted } from 'vue'
import { useRoute } from 'vue-router'
import AppNav from './components/AppNav.vue'
import SearchPalette from './components/SearchPalette.vue'
import { paletteOpen } from './lib/palette'

const route = useRoute()

// Search is one keystroke away from every page (Ctrl K, or Cmd K on a Mac): the palette opens over the page.
function onKey(e: KeyboardEvent) {
  if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k' && !route.meta.bare) {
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
  <div v-else class="app">
    <AppNav />
    <main class="main"><RouterView /></main>
    <SearchPalette v-if="paletteOpen && route.name !== 'search'" @close="closeSearch" />
  </div>
</template>
