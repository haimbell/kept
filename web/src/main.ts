import { createApp } from 'vue'
import App from './App.vue'
import { i18n, setLocale, type Locale } from './i18n'
import { router } from './router'
import './styles.css'

// Before sign-in, follow the browser's language when we have it.
const browser = navigator.language.split('-')[0]
setLocale((browser === 'he' ? 'he' : 'en') satisfies Locale)

createApp(App).use(i18n).use(router).mount('#app')
