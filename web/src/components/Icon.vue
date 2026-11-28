<script setup lang="ts">
/** The designs' line icons. Add a name and its paths here; keep them 24×24, stroke only. */
const paths = {
  today: '<rect x="3" y="5" width="18" height="16" rx="2"></rect><path d="M3 10h18M8 3v4M16 3v4"></path>',
  week: '<rect x="3" y="5" width="18" height="16" rx="2"></rect><path d="M9 5v16M15 5v16"></path>',
  attention: '<path d="M6 16v-5a6 6 0 0 1 12 0v5l2 2H4z"></path><path d="M10 21h4"></path>',
  team: '<circle cx="9" cy="8" r="3.5"></circle><path d="M2.5 20a6.5 6.5 0 0 1 13 0M16 4.5a3.5 3.5 0 0 1 0 7M18 14a6 6 0 0 1 3.5 6"></path>',
  settings: '<circle cx="12" cy="12" r="3"></circle><path d="M12 2v3M12 19v3M2 12h3M19 12h3M4.9 4.9 7 7M17 17l2.1 2.1M4.9 19.1 7 17M17 7l2.1-2.1"></path>',
  search: '<circle cx="11" cy="11" r="7"></circle><path d="m20 20-4-4"></path>',
  plus: '<path d="M12 5v14M5 12h14"></path>',
  speaker: '<path d="M4 9v6h4l5 4V5L8 9z"></path><path d="M16 9a4 4 0 0 1 0 6"></path>',
  person: '<circle cx="12" cy="8" r="4"></circle><path d="M4 21a8 8 0 0 1 16 0"></path>',
  email: '<rect x="3" y="5" width="18" height="14" rx="2"></rect><path d="m3 7 9 6 9-6"></path>',
  calendar: '<rect x="3" y="5" width="18" height="16" rx="2"></rect><path d="M3 10h18"></path>',
  link: '<path d="M10 14a4 4 0 0 0 6 0l3-3a4 4 0 0 0-6-6l-1 1"></path><path d="M14 10a4 4 0 0 0-6 0l-3 3a4 4 0 0 0 6 6l1-1"></path>',
  recurring: '<path d="M4 12a8 8 0 0 1 14-5.3L20 9"></path><path d="M20 4v5h-5"></path><path d="M20 12a8 8 0 0 1-14 5.3L4 15"></path>',
  webhook: '<path d="M13 2 3 14h9l-1 8 10-12h-9z"></path>',
} as const

export type IconName = keyof typeof paths

defineProps<{ name: IconName; stroke?: number }>()
</script>

<template>
  <!-- eslint-disable-next-line vue/no-v-html -- static, trusted paths from this file -->
  <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" :stroke-width="stroke ?? 1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" v-html="paths[name]"></svg>
</template>
