<script setup lang="ts">
import { onBeforeUnmount, onMounted } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import AppNav from './components/AppNav.vue'

const route = useRoute()
const router = useRouter()

// Search is one keystroke away from every page (Ctrl K, or Cmd K on a Mac).
function onKey(e: KeyboardEvent) {
  if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k' && !route.meta.bare) {
    e.preventDefault()
    void router.push({ name: 'search' })
  }
}
onMounted(() => window.addEventListener('keydown', onKey))
onBeforeUnmount(() => window.removeEventListener('keydown', onKey))
</script>

<template>
  <RouterView v-if="route.meta.bare" />
  <div v-else class="app">
    <AppNav />
    <main class="main"><RouterView /></main>
  </div>
</template>
