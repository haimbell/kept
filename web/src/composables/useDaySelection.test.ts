import { describe, expect, it } from 'vitest'
import { constantItem, freeItem } from '../test/fixtures'
import { selectionQuery } from './useDaySelection'

describe('selectionQuery', () => {
  it('opens a constant or a free slot by its calendar key', () => {
    expect(selectionQuery(constantItem())).toEqual({ item: 'c:k1:2026-11-30T12:30:00Z' })
    expect(selectionQuery(freeItem())).toEqual({ item: 'f:2026-11-30T13:45:00Z' })
  })
})
