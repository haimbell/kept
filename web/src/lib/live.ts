import { onBeforeUnmount, onMounted, ref, watch, type Ref } from 'vue'

/**
 * What changed on the server, as it happens (GET /api/live, src/Kept.Api/Live). A page follows topics with useLive and
 * reloads what it shows when one changes: quietly (no "Loading…"), a few changes close together as one reload, and never
 * under the person's hands: while they drag on a calendar, type in a field or have a dialog open, it waits. After the
 * stream was lost, and when the tab comes back after a while away, everything followed reloads, so nothing is missed.
 * While a live reload lands, `liveMotion` is on: lists and the calendar animate what came, went and moved (styles.css).
 */
export type LiveTopic = 'plan' | 'incoming' | 'agents' | 'attention' | 'team' | 'sources'
export interface LiveEvent {
  topics: LiveTopic[]
  /** The people it is about; null: anyone in the org. */
  users: string[] | null
}

export const LIVE_PATH = '/api/live'
/** A few changes this close together are one reload. */
export const GATHER_MS = 300
/** How long after a live reload landed its arrivals glow (and leavers fade): the animations' length. */
export const MOTION_MS = 1800
/** While held, how often to look again. */
const HOLD_RETRY_MS = 700
/** Away from the tab longer than this: reload what is followed on return (a laptop lid, a long meeting). */
const AWAY_MS = 30_000

/** Connected, (re)connecting, or given up for now (signed out, offline): the Live dot by the date. */
export const liveStatus = ref<'connecting' | 'live' | 'offline'>('connecting')
/** On while a live reload is landing on screen; lists and the calendar animate only then, not on the person's own actions. */
export const liveMotion = ref(false)

interface Follower {
  topics: Set<LiveTopic>
  /** Only changes about this person (null users counts): Today follows its own person's plan, not the team's. */
  person: (() => string | null | undefined) | null
  reload: () => unknown
  timer: ReturnType<typeof setTimeout> | null
}

const followers = new Set<Follower>()
let source: { close: () => void } | null = null
let motionTimer: ReturnType<typeof setTimeout> | null = null
let hiddenAt: number | null = null

/** Something the person is in the middle of, which a reload could disturb. */
export function liveHeld(doc: Document = document): boolean {
  if (doc.querySelector('.blk.dragging, [aria-modal="true"], [data-live-hold]')) return true
  const el = doc.activeElement as HTMLElement | null
  return !!el && (el.isContentEditable || (/^(INPUT|TEXTAREA|SELECT)$/.test(el.tagName) && !(el as HTMLInputElement).readOnly && (el as HTMLInputElement).type !== 'checkbox' && (el as HTMLInputElement).type !== 'radio'))
}

/** Whether a change is for this follower. */
export function concerns(f: Pick<Follower, 'topics' | 'person'>, e: LiveEvent): boolean {
  if (!e.topics.some((t) => f.topics.has(t))) return false
  const me = f.person?.()
  return !f.person || !me || e.users === null || e.users.includes(me)
}

function schedule(f: Follower, delay = GATHER_MS) {
  if (f.timer) return
  f.timer = setTimeout(() => void run(f), delay)
}

async function run(f: Follower) {
  f.timer = null
  if (!followers.has(f)) return
  if (typeof document !== 'undefined' && liveHeld()) return schedule(f, HOLD_RETRY_MS)
  liveMotion.value = true
  if (motionTimer) clearTimeout(motionTimer)
  try {
    await f.reload()
  } catch {
    // A failed quiet reload leaves the page as it was; the next change or reconnect tries again.
  } finally {
    motionTimer = setTimeout(() => (liveMotion.value = false), MOTION_MS)
  }
}

/** Hands a change to whoever follows it. Exported for the mock source and tests. */
export function deliver(e: LiveEvent) {
  for (const f of followers) if (concerns(f, e)) schedule(f)
}

function everything() {
  for (const f of followers) schedule(f)
}

/** The real stream. EventSource reconnects by itself after a drop; a refused stream (signed out, a 5xx) closes it, so
 * that case retries here, slower each time. */
function connect(): { close: () => void } {
  let es: EventSource | null = null
  let retry: ReturnType<typeof setTimeout> | null = null
  let wait = 2000
  let lost = false
  const open = () => {
    liveStatus.value = 'connecting'
    es = new EventSource(LIVE_PATH, { withCredentials: true })
    es.onopen = () => {
      liveStatus.value = 'live'
      wait = 2000
      if (lost) everything()
      lost = false
    }
    es.onmessage = (m) => {
      try {
        deliver(JSON.parse(m.data) as LiveEvent)
      } catch {
        // Not ours.
      }
    }
    es.onerror = () => {
      lost = true
      if (es?.readyState === EventSource.CLOSED) {
        liveStatus.value = 'offline'
        es = null
        retry = setTimeout(open, wait)
        wait = Math.min(wait * 2, 60_000)
      } else {
        liveStatus.value = 'connecting'
      }
    }
  }
  open()
  return {
    close() {
      if (retry) clearTimeout(retry)
      es?.close()
    },
  }
}

/** Mock mode (npm run dev:mock, ui-check): no stream; a test page sends `window.dispatchEvent(new CustomEvent('kept:live', { detail }))`. */
function mockSource(): { close: () => void } {
  const on = (e: Event) => deliver((e as CustomEvent<LiveEvent>).detail)
  window.addEventListener('kept:live', on)
  liveStatus.value = 'live'
  // To watch it by hand: Shift+L flips the mock between now and a moment later (src/mock/live.ts) and says so, as the
  // server would; ?mockLive does it once, 3 seconds after the page opens.
  const world = (later: boolean) => (document.cookie = later ? 'kept-mock-live=1; path=/' : 'kept-mock-live=; max-age=0; path=/')
  let later = false
  const flip = () => {
    later = !later
    world(later)
    deliver({ topics: ['plan', 'incoming', 'agents', 'attention'], users: null })
  }
  const onKey = (e: KeyboardEvent) => e.shiftKey && e.key === 'L' && !liveHeld() && flip()
  world(false)
  window.addEventListener('keydown', onKey)
  const auto = new URLSearchParams(location.search).has('mockLive') ? setTimeout(flip, 3000) : null
  return {
    close: () => {
      window.removeEventListener('kept:live', on)
      window.removeEventListener('keydown', onKey)
      if (auto) clearTimeout(auto)
    },
  }
}

function onVisibility() {
  if (document.visibilityState === 'hidden') hiddenAt = Date.now()
  else if (hiddenAt !== null && Date.now() - hiddenAt > AWAY_MS) everything()
  if (document.visibilityState === 'visible') hiddenAt = null
}

function start() {
  if (source || typeof window === 'undefined' || typeof document === 'undefined') return
  source = import.meta.env.MODE === 'mock' ? mockSource() : typeof EventSource === 'undefined' ? null : connect()
  document.addEventListener('visibilitychange', onVisibility)
}

function stop() {
  if (!source) return
  source.close()
  source = null
  liveStatus.value = 'connecting'
  document.removeEventListener('visibilitychange', onVisibility)
}

/** Follow topics until the returned function is called. Pages use useLive; this is for tests and non-component code. */
export function follow(topics: LiveTopic[], reload: () => unknown, options: { person?: () => string | null | undefined } = {}): () => void {
  const f: Follower = { topics: new Set(topics), person: options.person ?? null, reload, timer: null }
  followers.add(f)
  start()
  return () => {
    followers.delete(f)
    if (f.timer) clearTimeout(f.timer)
    if (followers.size === 0) stop()
  }
}

/**
 * Follow topics for as long as the calling component is on screen: `reload` runs (quietly) when one of them changes.
 * With `person`, only changes about that person (or anyone) count.
 */
export function useLive(topics: LiveTopic[], reload: () => unknown, options: { person?: () => string | null | undefined } = {}) {
  let unfollow: (() => void) | null = null
  onMounted(() => (unfollow = follow(topics, reload, options)))
  onBeforeUnmount(() => unfollow?.())
}

/**
 * The keys of items a live reload changed in place (same key, different signature), for a short pulse; empty again once
 * the motion is over. Changes the person made themselves never pulse.
 */
export function useLiveChanges<T>(items: () => readonly T[], key: (item: T) => string, signature: (item: T) => string): Ref<Set<string>> {
  const changed = ref(new Set<string>())
  let last = new Map<string, string>()
  let timer: ReturnType<typeof setTimeout> | null = null
  watch(items, (list) => {
    const next = new Map(list.map((i) => [key(i), signature(i)] as const))
    if (liveMotion.value) {
      const hit = new Set([...next].filter(([k, s]) => last.has(k) && last.get(k) !== s).map(([k]) => k))
      if (hit.size) {
        changed.value = hit
        if (timer) clearTimeout(timer)
        timer = setTimeout(() => (changed.value = new Set()), MOTION_MS)
      }
    }
    last = next
  }, { immediate: true })
  onBeforeUnmount(() => timer && clearTimeout(timer))
  return changed
}
