import { ref } from 'vue'
import { incomingApi, type FeedbackResult, type IncomingItem, type SourcesStatus } from '../api/incoming'
import type { FeedbackKind } from '../lib/incoming'

/**
 * Today's Incoming feed and sources status: what came in today, and one-tap feedback on each item. An action replaces
 * the item with the server's copy, so the line underneath ("Planned at 11:30") always says what is true now.
 */
export function useIncoming() {
  const items = ref<IncomingItem[]>([])
  const hasMore = ref(false)
  const status = ref<SourcesStatus | null>(null)
  const failed = ref(false)
  const busy = ref<string | null>(null)
  /** The last action's effect, per item: dropped, deferred, created, policyOwned, recorded, done, keptOpen, failed. */
  const effects = ref<Record<string, string>>({})

  async function load() {
    failed.value = false
    const [page, sources] = await Promise.all([incomingApi.list({ today: true, pageSize: 50 }).catch(() => null), incomingApi.sourcesStatus().catch(() => null)])
    failed.value = page === null
    items.value = page?.items ?? []
    hasMore.value = page?.hasMore ?? false
    status.value = sources
  }

  function replace(item: IncomingItem) {
    items.value = items.value.map((i) => (i.id === item.id ? item : i))
  }

  async function run(id: string, action: () => Promise<string>) {
    busy.value = id
    try {
      effects.value = { ...effects.value, [id]: await action() }
      return effects.value[id]
    } catch {
      effects.value = { ...effects.value, [id]: 'failed' }
      return 'failed'
    } finally {
      busy.value = null
    }
  }

  /** Not relevant, Not now or Wrong. Returns the effect. */
  const feedback = (item: IncomingItem, kind: FeedbackKind) =>
    run(item.id, async () => {
      const result: FeedbackResult = await incomingApi.feedback(item.id, kind)
      replace(result.item)
      return result.effect
    })

  /** Done in the source: confirm, or keep the task open. */
  const confirmDone = (item: IncomingItem) =>
    run(item.id, async () => {
      await incomingApi.confirmDone(item.id)
      replace({ ...item, suggestDone: false, work: item.work ? { ...item.work, status: 'done' } : null })
      return 'done'
    })

  const keepOpen = (item: IncomingItem) =>
    run(item.id, async () => {
      await incomingApi.keepOpen(item.id)
      replace({ ...item, suggestDone: false })
      return 'keptOpen'
    })

  return { items, hasMore, status, failed, busy, effects, load, feedback, confirmDone, keepOpen }
}
