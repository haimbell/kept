import { computed, reactive, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiError } from '../api/http'
import { memberApi, type AttentionList, type AttentionTask, type FitSummary } from '../api/member'
import { routinesApi } from '../api/routines'
import { formatEffort } from '../lib/effort'
import { parseEffort } from '../lib/duration'
import { formatSlot, fromLocalInput } from '../lib/moveSlots'
import { formatMinutes, formatTime, todayIn } from '../lib/time'
import { currentUser } from '../session'

/** One thing that needs the person, keyed as the forms and the URL know it: u:task, a:task, r:routine, m:commitment, f:task (given, doesn't fit), t:planEvent. */
export interface AttentionEntry {
  key: string
  kind: 'unassigned' | 'toAccept' | 'routine' | 'missed' | 'doesntFit' | 'team'
  title: string
  from: string | null
}

/** Every item in the order the forms show them: missions to claim, tasks and routines to accept, missed commitments, work you gave that doesn't fit, team moves. */
export function attentionEntries(list: AttentionList | null): AttentionEntry[] {
  if (!list) return []
  return [
    ...list.unassigned.map((u) => ({ key: `u:${u.task.id}`, kind: 'unassigned' as const, title: u.task.title, from: null })),
    ...list.toAccept.map((a) => ({ key: `a:${a.task.id}`, kind: 'toAccept' as const, title: a.task.title, from: a.from ?? a.source ?? null })),
    ...(list.routines ?? []).map((r) => ({ key: `r:${r.id}`, kind: 'routine' as const, title: r.title, from: r.from })),
    ...list.missed.map((m) => ({ key: `m:${m.commitmentId}`, kind: 'missed' as const, title: m.task.title, from: null })),
    ...(list.doesntFit ?? []).map((f) => ({ key: `f:${f.taskId}`, kind: 'doesntFit' as const, title: f.title, from: f.person })),
    ...list.team.map((e) => ({ key: `t:${e.planEventId}`, kind: 'team' as const, title: e.taskTitle, from: e.person })),
  ]
}

/**
 * Needs attention's state and actions (design: Attention), shared by Today's strip and its forms: claim a mission
 * (first claim wins, with room in the window), accept a task with your own estimate and time, pick a time, or say you
 * can't by then (with why), accept a manager's routine once (with your own estimate for each cycle),
 * say what happened to a missed commitment and when instead, and mark a team move as seen.
 */
export function useAttention() {
  const { t, locale } = useI18n()
  const zone = computed(() => currentUser.value?.timeZone ?? Intl.DateTimeFormat().resolvedOptions().timeZone)
  const list = ref<AttentionList | null>(null)
  const failed = ref(false)
  const now = ref(new Date().toISOString())
  const busy = ref<string | null>(null)
  const messages = reactive<Record<string, string>>({})
  /** Called after every action that went through, so the plan around the forms can reload. */
  let onChanged: (() => void) | null = null

  /** Shows a list, with a form for each item to accept and each missed commitment (prefilled from its fit). */
  function set(next: AttentionList) {
    for (const a of next.toAccept) acceptForm(a.task.id, a.held?.at(-1)?.end ?? a.fit?.placement.at(-1)?.end ?? '', a.task.managerEffortSeconds ?? a.task.effectiveEffortSeconds)
    for (const m of next.missed) missedForm(m.commitmentId, m.placed?.at(-1)?.end ?? m.fit?.placement.at(-1)?.end)
    for (const r of next.routines ?? []) routineAccept[r.id] ??= { estimate: formatEffort(r.effortMinutes * 60, locale.value) }
    list.value = next
    now.value = new Date().toISOString()
    failed.value = false
  }
  async function load() {
    try {
      set(await memberApi.attention())
    } catch {
      failed.value = true
    }
  }

  const entries = computed(() => attentionEntries(list.value))
  const count = computed(() => entries.value.length)
  const fmt = (m: number) => formatMinutes(m, locale.value)
  const time = (i: string) => formatTime(i, zone.value, locale.value)
  const when = (i: string) => (todayIn(zone.value, new Date(i)) === todayIn(zone.value) ? t('task.todayAt', { time: time(i) }) : formatSlot(i, zone.value, locale.value))

  function minutesTo(at: string | null) {
    return at ? Math.round((Date.parse(at) - Date.parse(now.value)) / 60_000) : null
  }
  function policyLine(task: AttentionTask) {
    const p = task.policy
    return p ? t('attention.policyLine', { name: p.name, target: fmt(p.targetMinutes), deadline: fmt(p.deadlineMinutes) }) : null
  }
  /** Its deadline (or, without one, its target) has passed: the fit was checked from now instead. */
  function windowPassed(task: AttentionTask) {
    return (minutesTo(task.deadlineAt ?? task.targetAt) ?? 1) <= 0
  }
  function fitLine(fit: FitSummary | null, late = false) {
    if (!fit) return null
    if (!fit.fits || !fit.placement[0]) return t(late ? 'attention.noRoomLate' : 'attention.noRoom')
    const moves = fit.moves.filter((m) => m.title && m.after[0]).slice(0, 2).map((m) => t('attention.wouldMove', { title: m.title!, when: when(m.after[0]!.start) }))
    const unnamed = fit.moves.length - moves.length
    if (fit.moves.length === 0) return t('attention.fitsClean', { when: when(fit.placement[0].start) })
    return [t('attention.couldTake', { when: when(fit.placement[0].start) }), ...moves, unnamed > 0 ? t('attention.moreMoves', { n: unnamed }, unnamed) : ''].filter(Boolean).join(' ')
  }

  async function run(key: string, action: () => Promise<unknown>, onError?: (e: unknown) => string) {
    busy.value = key
    delete messages[key]
    try {
      await action()
      await load()
      onChanged?.()
    } catch (e) {
      messages[key] = onError?.(e) ?? t('attention.failed')
    } finally {
      busy.value = null
    }
  }

  /** After an answer given elsewhere (DoesntFitCard): the list, and the plan around it. */
  async function refresh() {
    await load()
    onChanged?.()
  }

  // ---- Unassigned ----
  function claim(id: string) {
    return run(`u:${id}`, () => memberApi.claim(id), (e) => {
      if (e instanceof ApiError && e.status === 409) {
        void load()
        return t('attention.claimConflict')
      }
      return t('attention.failed')
    })
  }

  // ---- To accept: your estimate and Kept's time, a time of your own, or can't by then (with why) ----
  const accept = reactive<Record<string, { estimate: string; when: string; custom: string; proposing: boolean; cant: boolean; reason: string; drop: boolean }>>({})
  /** when: the end of the time Kept holds (or would find) for it; Accept makes it firm there. None: straight to Pick a time. */
  function acceptForm(id: string, when: string, effortSeconds: number) {
    return (accept[id] ??= { estimate: formatEffort(effortSeconds, locale.value), when, custom: '', proposing: !when, cant: false, reason: '', drop: false })
  }
  function commit(id: string) {
    const f = accept[id]!
    const seconds = parseEffort(f.estimate)
    if (seconds === null) {
      messages[`a:${id}`] = t('add.effortUnclear')
      return
    }
    if (f.proposing) {
      // Pick a time: it moves to when you'll do it, and is due when that ends.
      const start = f.custom ? fromLocalInput(f.custom, zone.value) : ''
      if (!start) return
      const due = new Date(Date.parse(start) + seconds * 1000).toISOString()
      return run(`a:${id}`, () => memberApi.commit(id, due, seconds, true, start), (e) =>
        e instanceof ApiError && e.status === 400 ? Object.values(e.fieldErrors)[0]?.[0] ?? t('attention.failed') : t('attention.failed'))
    }
    if (!f.when) return
    return run(`a:${id}`, () => memberApi.commit(id, f.when, seconds, false))
  }
  function cantByThen(id: string) {
    const reason = accept[id]!.reason.trim()
    if (!reason) return
    return run(`a:${id}`, () => memberApi.cantByThen(id, reason))
  }

  /** From a source (a meeting's action item): nobody to hand it back to, so it is dropped, alone or with things like it. */
  function notRelevant(id: string, similar: boolean) {
    return run(`a:${id}`, () => memberApi.notRelevant(id, similar))
  }

  // ---- Seen: logged once per task per visit, from the push or in the app ----
  const seenSent = new Set<string>()
  function markSeen(ids: string[], via: 'push' | 'app') {
    for (const id of ids) {
      if (seenSent.has(id)) continue
      seenSent.add(id)
      void memberApi.seen(id, via).catch(() => seenSent.delete(id))
    }
  }

  // ---- A routine from your manager: accept once, with your estimate if it differs from theirs ----
  const routineAccept = reactive<Record<string, { estimate: string }>>({})
  function acceptRoutine(id: string) {
    const item = list.value?.routines.find((r) => r.id === id)
    const seconds = parseEffort(routineAccept[id]?.estimate ?? '')
    if (!item || seconds === null) {
      messages[`r:${id}`] = t('add.effortUnclear')
      return
    }
    const minutes = Math.max(1, Math.round(seconds / 60))
    return run(`r:${id}`, () => routinesApi.accept(id, minutes === item.effortMinutes ? undefined : minutes))
  }

  // ---- Missed: what happened, when instead ----
  const missed = reactive<Record<string, { note: string; when: string; custom: string }>>({})
  /** when: the end of where the plan already has it, or of a fresh slot; none, straight to Pick a time. */
  function missedForm(id: string, when: string | undefined) {
    return (missed[id] ??= { note: '', when: when ?? 'custom', custom: '' })
  }
  function missedDue(id: string) {
    const f = missed[id]!
    return f.when === 'custom' ? (f.custom ? fromLocalInput(f.custom, zone.value) : '') : f.when
  }
  function pastWindow(item: AttentionList['missed'][number]) {
    const due = missedDue(item.commitmentId)
    const windowEnd = item.task.deadlineAt ?? item.dueAt
    return !!due && Date.parse(due) > Date.parse(windowEnd)
  }
  function reschedule(item: AttentionList['missed'][number]) {
    const due = missedDue(item.commitmentId)
    if (!due) return
    return run(`m:${item.commitmentId}`, () => memberApi.reschedule(item.commitmentId, due, missed[item.commitmentId]!.note.trim() || undefined), (e) =>
      e instanceof ApiError && e.status === 400 ? Object.values(e.fieldErrors)[0]?.[0] ?? t('attention.failed') : t('attention.failed'))
  }

  /**
   * Kept already moved missed work (the plan placed it after the miss): Confirm makes that its new time, due when the
   * placed block ends. Past the company's window it first needs what happened (as any new time does): false, and the
   * form is set to that time for the note.
   */
  function confirmPlaced(item: AttentionList['missed'][number]): boolean {
    const end = item.placed?.at(-1)?.end
    if (!end) return false
    const f = missed[item.commitmentId]!
    f.when = end
    if (pastWindow(item) && !f.note.trim()) return false
    void reschedule(item)
    return true
  }
  /** Pick another time: the form's own date and time instead of Kept's. */
  function pickAnother(item: AttentionList['missed'][number]) {
    missed[item.commitmentId]!.when = 'custom'
  }

  return {
    list, failed, busy, messages, entries, count, accept, missed, routineAccept,
    load, refresh, set, fmt, time, when, minutesTo, windowPassed, policyLine, fitLine, run, claim, commit, cantByThen, notRelevant, markSeen, acceptRoutine, pastWindow, reschedule,
    confirmPlaced, pickAnother,
    changed: (fn: () => void) => (onChanged = fn),
  }
}

export type Attention = ReturnType<typeof useAttention>
