import type { ClientRow, Tier, TierColour, TierSource } from '../api/clients'

/** The tone class for a tier's colour (scoped styles map each to tokens); unknown tiers are neutral. */
export function tierTone(tiers: Pick<Tier, 'name' | 'colour'>[], name: string | null | undefined): TierColour {
  if (!name) return 'neutral'
  return tiers.find((t) => t.name.toLowerCase() === name.toLowerCase())?.colour ?? 'neutral'
}

/** The label key for where a tier came from. */
export const sourceKey = (source: TierSource) => `clients.source.${source}`

/** One row's checkbox: in or out of the selection. */
export function toggleOne(selected: string[], id: string): string[] {
  return selected.includes(id) ? selected.filter((x) => x !== id) : [...selected, id]
}

/** The header checkbox: select the whole page, or clear it when it is all selected already. Other pages' picks stay. */
export function togglePage(selected: string[], pageIds: string[]): string[] {
  return allOnPage(selected, pageIds) ? selected.filter((x) => !pageIds.includes(x)) : [...new Set([...selected, ...pageIds])]
}

export const allOnPage = (selected: string[], pageIds: string[]) => pageIds.length > 0 && pageIds.every((id) => selected.includes(id))

/** The pick shows a "CRM says X" note when it overrides a different CRM value. */
export const overridesCrm = (row: Pick<ClientRow, 'source' | 'crmTier' | 'keptTier'>) =>
  row.source === 'kept' && !!row.crmTier && row.crmTier.toLowerCase() !== row.keptTier?.toLowerCase()

/** A tier colour as CSS variables (--t-bg, --t-ink, --t-dot) built on the design tokens; components style with those. */
export function toneVars(colour: TierColour): Record<string, string> {
  const [bg, ink, dot] = tones[colour] ?? tones.neutral
  return { '--t-bg': bg, '--t-ink': ink, '--t-dot': dot }
}

const tones: Record<TierColour, [string, string, string]> = {
  accent: ['var(--accent)', '#fff', 'var(--accent)'],
  blue: ['var(--due-bg)', 'var(--due-ink)', 'var(--deadline-line)'],
  neutral: ['var(--line-soft)', 'var(--ink-2)', 'var(--faint)'],
  green: ['var(--ok-bg)', 'var(--ok-ink)', 'var(--constant-line)'],
  amber: ['var(--risk-bg)', 'var(--risk-ink)', 'var(--risk)'],
  violet: ['var(--strict-bg)', 'var(--strict-ink)', 'var(--client-line)'],
  rose: ['#ffe4e6', '#9f1239', '#e11d48'],
}
