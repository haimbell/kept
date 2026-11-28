import { createI18n } from 'vue-i18n'

export type Locale = 'en' | 'he'
type Messages = Record<string, unknown>

export const locales: { code: Locale; name: string }[] = [
  { code: 'en', name: 'English' },
  { code: 'he', name: 'עברית' },
]

const rtlLocales = new Set<string>(['he', 'ar', 'fa', 'ur'])

export function directionOf(locale: string): 'rtl' | 'ltr' {
  return rtlLocales.has(locale.split('-')[0] ?? locale) ? 'rtl' : 'ltr'
}

/**
 * Every feature has its own locales/{locale}/{feature}.json; the file name is the namespace, so
 * locales/en/today.json's "title" is t('today.title'). Add a file per feature, in every locale.
 */
export function mergeLocaleFiles(files: Record<string, Messages>): Record<string, Record<string, Messages>> {
  const messages: Record<string, Record<string, Messages>> = {}
  for (const [path, content] of Object.entries(files)) {
    const match = /locales\/([^/]+)\/([^/]+)\.json$/.exec(path)
    if (!match) continue
    const [, locale, feature] = match as unknown as [string, string, string]
    ;(messages[locale] ??= {})[feature] = content
  }
  return messages
}

export const localeFiles = import.meta.glob<Messages>('./locales/*/*.json', { eager: true, import: 'default' })

export const i18n = createI18n({
  legacy: false,
  locale: 'en',
  fallbackLocale: 'en',
  messages: mergeLocaleFiles(localeFiles),
})

/** Switches the UI language and mirrors the layout for right-to-left languages. */
export function setLocale(locale: Locale) {
  i18n.global.locale.value = locale
  document.documentElement.lang = locale
  document.documentElement.dir = directionOf(locale)
}
