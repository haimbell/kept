import type { ManagerDay, ManagerItem } from '../api/team'
import type { Block } from '../api/plan'
import type { CalendarItem, CalendarVariant } from './planCalendar'

/**
 * A manager's day (Person and the admin's Today card) as calendar items. Runs of short tasks back to back (a morning of
 * 15-minute follow-ups) become one "N tasks" block: drawn one by one they are slivers nobody can read or click. The
 * group keeps its tasks, so a click can list them.
 */
export interface ManagerEntry {
  item: ManagerItem
  /** The tasks a group stands for, in order; null for a single item. */
  group: ManagerItem[] | null
}

/**
 * Tasks of SHORT_MS or less, each starting within GAP_MS of the last one's end, group when there are at least GROUP_MIN
 * of them, or two when one is a sliver (under TINY_MS, too thin for a line of text at the week's scale).
 */
const SHORT_MS = 30 * 60_000
const TINY_MS = 20 * 60_000
const GAP_MS = 5 * 60_000
const GROUP_MIN = 3
const length = (i: ManagerItem) => ms(i.end) - ms(i.start)

const variant: Record<ManagerItem['kind'], CalendarVariant> = { task: 'deadline', busy: 'internal', off: 'off', free: 'free' }
const ms = (iso: string) => new Date(iso).getTime()
const short = (i: ManagerItem) => i.kind === 'task' && length(i) <= SHORT_MS

export function managerEntries(day: ManagerDay): Map<string, ManagerEntry> {
  const entries = new Map<string, ManagerEntry>()
  const items = [...day.items].sort((a, b) => a.start.localeCompare(b.start))
  let run: ManagerItem[] = []
  const flush = () => {
    if (run.length >= GROUP_MIN || (run.length === 2 && run.some((i) => length(i) < TINY_MS))) {
      const first = run[0]!
      const last = run[run.length - 1]!
      entries.set(`group:${first.start}`, { item: { ...first, end: last.end, taskId: null, title: null, fromYou: run.some((i) => i.fromYou) }, group: run })
    } else for (const i of run) entries.set(`${i.kind}:${i.start}`, { item: i, group: null })
    run = []
  }
  for (const i of items) {
    if (i.kind === 'free') {
      entries.set(`free:${i.start}`, { item: i, group: null })
      continue
    }
    const last = run[run.length - 1]
    if (short(i) && (!last || ms(i.start) - ms(last.end) <= GAP_MS)) {
      run.push(i)
      continue
    }
    flush()
    if (short(i)) run.push(i)
    else entries.set(`${i.kind}:${i.start}`, { item: i, group: null })
  }
  flush()
  return entries
}

export function calendarItems(entries: Map<string, ManagerEntry>): CalendarItem[] {
  return [...entries].sort(([, a], [, b]) => a.item.start.localeCompare(b.item.start)).map(([key, { item: i }]) => ({ key, variant: variant[i.kind], start: i.start, end: i.end, source: { type: 'free', span: { start: i.start, end: i.end } } }))
}

/**
 * A group's label: "14 tasks · Follow up on new lead" when they share what comes before " · " in their titles,
 * otherwise "6 tasks". `count` gives the localised "N tasks".
 */
export function groupLabel(group: ManagerItem[], count: (n: number) => string): string {
  const heads = new Set(group.map((i) => (i.title ?? '').split(' · ')[0]!.trim()))
  const [head] = heads
  return heads.size === 1 && head ? `${count(group.length)} · ${head}` : count(group.length)
}

/** How many lines of title fit in a block this tall (pixels), at least one. */
export const titleLines = (height: number) => Math.max(1, Math.floor((height - 6) / 15))

/**
 * The same grouping for a plan drawn like the person's own (Today, Week): task blocks that are short and back to back
 * become one item, keyed `g:<start>`, standing for the blocks in `groups`. Done work stays on its own, marked done, unless
 * `done` is set (a manager's view of someone's plan, where past tickets are read by state): then it groups too, and a run
 * only holds blocks of one state (Block.state), so a group is coloured by it.
 */
export function groupBlocks(items: CalendarItem[], options: { done?: boolean } = {}): { items: CalendarItem[]; groups: Map<string, Block[]> } {
  const out: CalendarItem[] = []
  const groups = new Map<string, Block[]>()
  let run: CalendarItem[] = []
  const len = (i: CalendarItem) => ms(i.end) - ms(i.start)
  const isShort = (i: CalendarItem) => i.source.type === 'block' && !!i.source.block.task && (options.done || !i.source.block.task.done) && len(i) <= SHORT_MS
  const state = (i: CalendarItem) => (i.source as { block: Block }).block.state ?? null
  const flush = () => {
    if (run.length >= GROUP_MIN || (run.length === 2 && run.some((i) => len(i) < TINY_MS))) {
      const key = `g:${run[0]!.start}`
      groups.set(key, run.map((i) => (i.source as { block: Block }).block))
      out.push({ key, variant: 'deadline', start: run[0]!.start, end: run[run.length - 1]!.end, source: { type: 'group', blocks: groups.get(key)! } })
    } else out.push(...run)
    run = []
  }
  for (const i of [...items].sort((a, b) => a.start.localeCompare(b.start))) {
    const last = run[run.length - 1]
    if (isShort(i) && (!last || (ms(i.start) - ms(last.end) <= GAP_MS && state(i) === state(last)))) {
      run.push(i)
      continue
    }
    flush()
    if (isShort(i)) run.push(i)
    else out.push(i)
  }
  flush()
  return { items: out, groups }
}

/** A group's label from its blocks, as groupLabel does for a manager's items. */
export const blockGroupLabel = (blocks: Block[], count: (n: number) => string) =>
  groupLabel(blocks.map((b) => ({ kind: 'task', start: b.start, end: b.end, title: b.task?.title ?? null, taskId: b.task?.id ?? null, fromYou: false })), count)
