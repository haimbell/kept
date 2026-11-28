import type { SearchHit, SearchType } from '../api/search'

/** Text split into plain and matched parts, to draw the query's words in <mark> without any HTML. */
export function highlight(text: string, query: string): { text: string; mark: boolean }[] {
  const words = query.trim().split(/\s+/).filter((w) => w.length > 0).map((w) => w.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'))
  if (!words.length) return [{ text, mark: false }]
  // Splitting on a capturing group alternates plain text (even) and matches (odd).
  return text
    .split(new RegExp(`(${words.join('|')})`, 'iu'))
    .map((part, i) => ({ text: part, mark: i % 2 === 1 }))
    .filter((p) => p.text.length > 0)
}

/** The palette's groups, in the design's order. */
export const groupOrder: SearchType[] = ['goal', 'task', 'history', 'ticket', 'person', 'policy']

export function groupHits(hits: SearchHit[]): { type: SearchType; hits: SearchHit[] }[] {
  return groupOrder.map((type) => ({ type, hits: hits.filter((h) => h.type === type) })).filter((g) => g.hits.length > 0)
}
