import type { MockAnswer } from './api'

/**
 * Admin → Connections with Twenty connected (scripts/ui-check.mjs "twenty-*"): the cookie kept-mock-twenty=live shows
 * the webhook Kept registered, =manual one Twenty refused, with the address and secret to add by hand (#163).
 */
const connection = (hook: 'live' | 'manual') => ({
  id: '01a2f0c0-0000-7000-8000-00000000c0de', provider: 'twenty', scope: 'org', displayName: 'Twenty CRM', status: 'active',
  connectedAt: '2026-11-21T09:00:00Z', lastSyncedAt: '2026-12-01T08:27:00Z', lastError: null, label: null, private: false, sample: false,
  twenty: {
    baseUrl: 'https://crm.halden.example', linkUrl: null, tierField: null, tierMap: null, detectedTierField: 'clientTier', includeAutoCreated: false,
    tasks: { enabled: true, open: 41, assigned: 17, readAt: '2026-12-01T08:27:00Z', error: null },
    webhook: hook === 'live'
      ? { registered: true, lastEventAt: '2026-12-01T08:28:30Z', error: null, url: null, secret: null }
      : { registered: false, lastEventAt: null, error: 'Forbidden resource', url: 'https://kept.halden.example/api/hooks/twenty/01a2f0c0-0000-7000-8000-00000000c0de',
          secret: '3f9c2b7e41d08a6c5e2f19b7d4a06c83e5b1f2a9c7d04e6b8a3f5c1d2e9b7a04' },
  },
})

const provider = {
  provider: 'twenty', name: { en: 'Twenty CRM', he: 'Twenty CRM' }, icon: 'crm', scope: 'org', needsConsent: false,
  summary: { en: 'Clients, account owners, tier field', he: 'לקוחות, בעלי תיקים, שדה דרגה' }, reads: [], never: [], facts: [], connect: null, app: null, appConfigured: null,
}

export function withTwenty(cookie: string, path: string, found: MockAnswer): MockAnswer {
  const hook = /kept-mock-twenty=(live|manual)/.exec(cookie)?.[1] as 'live' | 'manual' | undefined
  if (!hook || found.status !== 200) return found
  if (path === '/api/sources/providers') return { ...found, body: { providers: [provider] } }
  if (path === '/api/connections') return { ...found, body: { ...(found.body as object), crmConnected: true, org: [connection(hook)] } }
  return found
}
