import type { Overlap } from '../api/plan'

type T = (key: string, values?: Record<string, unknown>, plural?: number) => string

/**
 * What a pinned block sits on, in a few words: the one thing by name ("Leadership sync", "time off"), several of a
 * kind by count ("2 meetings"), or a mix as "3 things".
 */
export function overlapWhat(overlaps: Overlap[], t: T): string {
  if (overlaps.length === 0) return ''
  if (overlaps.length === 1) {
    const o = overlaps[0]!
    return o.kind === 'meeting' || o.kind === 'block' ? o.title : t(`planEdit.overlapKind.${o.kind}`)
  }
  const kinds = new Set(overlaps.map((o) => o.kind))
  const n = overlaps.length
  return kinds.size === 1 ? t(`planEdit.overlapCount.${overlaps[0]!.kind}`, { n }, n) : t('planEdit.overlapCount.mixed', { n }, n)
}
