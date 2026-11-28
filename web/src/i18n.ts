import { createI18n } from 'vue-i18n'
import en from './locales/en.json'
import he from './locales/he.json'

export type Locale = 'en' | 'he'

export const locales: { code: Locale; name: string }[] = [
  { code: 'en', name: 'English' },
  { code: 'he', name: 'עברית' },
]

const rtlLocales = new Set<string>(['he', 'ar', 'fa', 'ur'])

export function directionOf(locale: string): 'rtl' | 'ltr' {
  return rtlLocales.has(locale.split('-')[0] ?? locale) ? 'rtl' : 'ltr'
}

export const i18n = createI18n({
  legacy: false,
  locale: 'en',
  fallbackLocale: 'en',
  messages: { en, he },
})

/** Switches the UI language and mirrors the layout for right-to-left languages. */
export function setLocale(locale: Locale) {
  i18n.global.locale.value = locale
  document.documentElement.lang = locale
  document.documentElement.dir = directionOf(locale)
}
