import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { loc, sourcesApi, type ConnectorApp, type ProviderInfo } from '../api/sources'
import type { IconName } from '../components/Icon.vue'

const providers = ref<ProviderInfo[]>([])
const apps = ref<ConnectorApp[]>([])
let loading: Promise<void> | null = null

/** Loads the provider catalog once per page load; reload() after an admin change. */
function ensure(force = false): Promise<void> {
  if (!loading || force) {
    loading = sourcesApi.providers().then(
      (r) => {
        providers.value = r.providers
        apps.value = r.apps
      },
      () => {
        loading = null
      },
    )
  }
  return loading
}

const icons: IconName[] = ['calendar', 'email', 'chat', 'docs', 'crm', 'webhook', 'inbox', 'code', 'github', 'ticket', 'link', 'person', 'recurring']

/** A catalog icon key as a known icon; anything else is a link. */
export function providerIcon(icon: string | null | undefined): IconName {
  return icons.includes(icon as IconName) ? (icon as IconName) : 'link'
}

/** "google-calendar" → "Google calendar": a readable name for a provider the catalog doesn't know. */
export function fallbackName(provider: string): string {
  const words = provider.replace(/[-_]+/g, ' ').trim()
  return words.charAt(0).toUpperCase() + words.slice(1)
}

/** For tests: put a catalog in place without the API. */
export function setProviders(list: ProviderInfo[], appList: ConnectorApp[] = []) {
  providers.value = list
  apps.value = appList
  loading = Promise.resolve()
}

/** The provider catalog (GET /api/sources/providers), shared by every screen that draws a source. */
export function useProviders() {
  void ensure()
  const { locale } = useI18n()
  const byProvider = computed(() => new Map(providers.value.map((p) => [p.provider, p])))
  return {
    providers,
    apps,
    reload: () => ensure(true),
    info: (provider: string) => byProvider.value.get(provider) ?? null,
    name: (provider: string) => {
      const info = byProvider.value.get(provider)
      return info ? loc(info.name, locale.value) : fallbackName(provider)
    },
    icon: (provider: string) => providerIcon(byProvider.value.get(provider)?.icon),
  }
}
