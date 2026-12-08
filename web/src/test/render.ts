import { createSSRApp, h, type Component } from 'vue'
import { renderToString } from 'vue/server-renderer'
import { createI18n } from 'vue-i18n'
import { createMemoryHistory, createRouter } from 'vue-router'
import { localeFiles, mergeLocaleFiles } from '../i18n'

const stub = { render: () => null }
const names = [
  'today', 'today-actual', 'work', 'team', 'login', 'password', 'settings-hours', 'settings-constants', 'settings-connections', 'settings-consent', 'settings-chatbot', 'settings-notifications', 'settings-language',
  'settings-people', 'settings-policies', 'settings-clients', 'settings-connector-apps', 'settings-ai-spend', 'settings-targets', 'settings-week', 'settings-holidays', 'settings-reminders',
]

/** Renders a component to HTML with the real messages and a router that knows the app's route names, at `path`. */
export async function render(component: Component, props: Record<string, unknown>, locale: 'en' | 'he' = 'en', path = '/today'): Promise<string> {
  const app = createSSRApp({ render: () => h(component, props) })
  app.use(createI18n({ legacy: false, locale, fallbackLocale: 'en', messages: mergeLocaleFiles(localeFiles) }))
  const routes = [...names.map((name) => ({ path: `/${name}`, name, component: stub })), { path: '/setup/:step', name: 'setup-step', component: stub }]
  const router = createRouter({ history: createMemoryHistory(), routes })
  app.use(router)
  await router.push(path)
  return renderToString(app)
}

/** The visible text of some HTML, whitespace collapsed. */
export const text = (html: string) =>
  html
    .replace(/<!--.*?-->/g, '')
    .replace(/<[^>]+>/g, ' ')
    .replace(/&#39;/g, "'")
    .replace(/&quot;/g, '"')
    .replace(/&lt;/g, '<')
    .replace(/&gt;/g, '>')
    .replace(/&amp;/g, '&')
    .replace(/\s+/g, ' ')
    .trim()
