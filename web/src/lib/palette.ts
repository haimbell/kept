import { ref } from 'vue'

/** Whether the search palette (Ctrl K) is open over the current page. */
export const paletteOpen = ref(false)

/** What the top bar's search box already had typed when it opened the palette; the palette starts from it. */
export const paletteQuery = ref('')
