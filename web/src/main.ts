import { createApp } from 'vue'
import App from './App.vue'
import { i18n, setLocale, type Locale } from './i18n'
import { appPath, registerServiceWorker } from './lib/push'
import { router } from './router'
import './styles.css'

// Before sign-in, follow the browser's language when we have it.
const browser = navigator.language.split('-')[0]
setLocale((browser === 'he' ? 'he' : 'en') satisfies Locale)

createApp(App).use(i18n).use(router).mount('#app')

// The push-only service worker (public/sw.js): it makes Kept installable and shows pushes. A click on a push sends an
// open window to the page it is about (Today with the item).
void registerServiceWorker()
navigator.serviceWorker?.addEventListener('message', (event: MessageEvent<{ type?: string; url?: unknown }>) => {
  const path = event.data?.type === 'kept:navigate' ? appPath(event.data.url) : null
  if (path) void router.push(path)
})
