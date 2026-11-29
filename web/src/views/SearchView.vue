<script setup lang="ts">
import { useRouter } from 'vue-router'
import SearchPalette from '../components/SearchPalette.vue'

/** /search: the same palette as Ctrl K, for a link or a bookmark. Closing it goes back. */
const router = useRouter()
function close() {
  if (window.history.length > 1) router.back()
  else void router.push({ name: 'today' })
}
</script>

<template>
  <SearchPalette @close="close" />
</template>
