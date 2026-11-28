import { describe, expect, it } from 'vitest'
import { directionOf } from './i18n'
import en from './locales/en.json'
import he from './locales/he.json'

describe('directionOf', () => {
  it('is right-to-left for Hebrew, including regional codes', () => {
    expect(directionOf('he')).toBe('rtl')
    expect(directionOf('he-IL')).toBe('rtl')
  })

  it('is left-to-right for English', () => {
    expect(directionOf('en')).toBe('ltr')
  })
})

describe('locales', () => {
  const keys = (obj: object, prefix = ''): string[] =>
    Object.entries(obj).flatMap(([k, v]) => (typeof v === 'object' ? keys(v, `${prefix}${k}.`) : [`${prefix}${k}`]))

  it('Hebrew has every English key', () => {
    expect(keys(he).sort()).toEqual(keys(en).sort())
  })
})
