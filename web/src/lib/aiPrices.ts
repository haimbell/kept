import type { AiProvider, ModelPrice } from '../api/ai'

/** Gemini's OpenAI-compatible listing may prefix ids with "models/"; prices are keyed by the bare name (as on the server). */
const bare = (model: string) => (model.toLowerCase().startsWith('models/') ? model.slice(7) : model).toLowerCase()

export interface EffectivePrice {
  price: ModelPrice | null
  /** yours: the admin's price on this provider; kept: Kept's table; null: no price, so spend counts 0. */
  source: 'yours' | 'kept' | null
}

/** The price the server meters a model at: the provider's own override first, then Kept's table. */
export function priceFor(provider: Pick<AiProvider, 'prices'>, model: string, defaults: readonly ModelPrice[]): EffectivePrice {
  const own = provider.prices.find((p) => bare(p.model) === bare(model))
  if (own) return { price: own, source: 'yours' }
  const kept = defaults.find((p) => bare(p.model) === bare(model))
  return kept ? { price: kept, source: 'kept' } : { price: null, source: null }
}

/** A price typed as text: a number 0 or more, else null. */
export const parsePrice = (text: string): number | null => {
  if (text.trim() === '') return null
  const n = Number(text)
  return Number.isFinite(n) && n >= 0 ? n : null
}
