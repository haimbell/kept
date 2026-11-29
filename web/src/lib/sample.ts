import type { SampleCounts } from '../api/sample'

/** The host every sample link points to: well-formed, clearly sample, never resolvable. */
export const sampleHost = 'sample.kept.invalid'

/** A link a sample source made: nothing to open. */
export function isSampleUrl(url: string | null | undefined): boolean {
  if (!url) return false
  try {
    return new URL(url).hostname === sampleHost
  } catch {
    return false
  }
}

/** The non-zero counts the removal confirmation lists, in a fixed order: [message key, count]. */
export function removalLines(counts: SampleCounts): [string, number][] {
  const order: (keyof SampleCounts)[] = ['connections', 'signals', 'tasks', 'meetings', 'clients', 'alerts', 'notifications']
  return order.filter((k) => counts[k] > 0).map((k) => [`sample.counts.${k}`, counts[k]])
}
