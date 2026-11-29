import { describe, expect, it } from 'vitest'
import { parsePrice, priceFor } from './aiPrices'

const kept = [{ model: 'gpt-5', inputPerMillion: 1.25, outputPerMillion: 10, cachedPerMillion: 1.25, speechPerMillionCharacters: 0 }]

describe('priceFor', () => {
  it("uses the admin's price first, then Kept's table, else none", () => {
    const own = { model: 'GPT-5', inputPerMillion: 1, outputPerMillion: 2, cachedPerMillion: 0, speechPerMillionCharacters: 0 }
    expect(priceFor({ prices: [own] }, 'gpt-5', kept)).toEqual({ price: own, source: 'yours' })
    expect(priceFor({ prices: [] }, 'gpt-5', kept).source).toBe('kept')
    expect(priceFor({ prices: [] }, 'models/gpt-5', kept).source).toBe('kept')
    expect(priceFor({ prices: [] }, 'llama3.3', kept)).toEqual({ price: null, source: null })
  })

  it('reads prices typed as text', () => {
    expect(parsePrice('2.5')).toBe(2.5)
    expect(parsePrice('0')).toBe(0)
    expect(parsePrice('')).toBeNull()
    expect(parsePrice('-1')).toBeNull()
    expect(parsePrice('abc')).toBeNull()
  })
})
