import type { ManagerItem } from '../api/team'

/**
 * Person screen: which kinds of item the manager hides on someone's week. Work you gave them is its own kind, so their
 * other tasks can be hidden without it. The choice is kept in this browser; storage may be blocked, so it never throws.
 */
export type WeekFilterKind = 'task' | 'fromYou' | 'busy' | 'free' | 'off'

export const weekFilterKinds: WeekFilterKind[] = ['task', 'fromYou', 'busy', 'free', 'off']

const KEY = 'kept.personWeek.hidden'

export const filterKindOf = (i: Pick<ManagerItem, 'kind' | 'fromYou'>): WeekFilterKind => (i.kind === 'task' && i.fromYou ? 'fromYou' : i.kind)

export function readHidden(): WeekFilterKind[] {
  try {
    const raw = JSON.parse(globalThis.localStorage?.getItem(KEY) ?? '[]') as unknown
    return Array.isArray(raw) ? weekFilterKinds.filter((k) => raw.includes(k)) : []
  } catch {
    return []
  }
}

export function writeHidden(hidden: WeekFilterKind[]) {
  try {
    globalThis.localStorage?.setItem(KEY, JSON.stringify(hidden))
  } catch {
    // Private mode or blocked storage: the filter holds for this visit only.
  }
}
