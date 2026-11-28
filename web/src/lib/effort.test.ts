import { describe, expect, it } from 'vitest'
import { formatEffort } from './effort'

describe('formatEffort', () => {
  it('reads like people say it', () => {
    expect(formatEffort(3, 'en')).toBe('3 sec')
    expect(formatEffort(900, 'en')).toBe('15 min')
    expect(formatEffort(3600, 'en')).toBe('1 hr')
    expect(formatEffort(5400, 'en')).toBe('1 hr 30 min')
  })

  it('follows the UI language', () => {
    expect(formatEffort(900, 'he')).not.toBe(formatEffort(900, 'en'))
  })
})
