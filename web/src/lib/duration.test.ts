import { describe, expect, it } from 'vitest'
import { parseEffort } from './duration'

describe('parseEffort', () => {
  it.each([
    ['4 h', 4 * 3600],
    ['1h30', 90 * 60],
    ['1.5 h', 90 * 60],
    ['45 min', 45 * 60],
    ['45', 45 * 60],
    ['1 d', 8 * 3600],
    ['3 ש׳', 3 * 3600],
    ['20 דק׳', 20 * 60],
  ])('reads %s', (text, seconds) => expect(parseEffort(text)).toBe(seconds))

  it.each(['', 'soon', '0', '4 h x'])('gives up on %s', (text) => expect(parseEffort(text)).toBeNull())
})
