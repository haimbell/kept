import { describe, expect, it } from 'vitest'
import { directionOf, localeFiles, locales, mergeLocaleFiles } from './i18n'

describe('directionOf', () => {
  it('is right-to-left for Hebrew, including regional codes', () => {
    expect(directionOf('he')).toBe('rtl')
    expect(directionOf('he-IL')).toBe('rtl')
  })

  it('is left-to-right for English', () => {
    expect(directionOf('en')).toBe('ltr')
  })
})

describe('locale files', () => {
  const keys = (obj: object, prefix = ''): string[] =>
    Object.entries(obj).flatMap(([k, v]) => (typeof v === 'object' && v !== null ? keys(v, `${prefix}${k}.`) : [`${prefix}${k}`]))
  const messages = mergeLocaleFiles(localeFiles)
  const features = (locale: string) => Object.keys(messages[locale] ?? {}).sort()

  it('merges each feature file under its name', () => {
    expect(features('en')).toContain('today')
    expect(features('en')).toContain('nav')
    expect((messages.en?.app as { name: string }).name).toBe('Kept')
  })

  for (const { code } of locales.filter((l) => l.code !== 'en')) {
    it(`${code} has a file for every English feature, and no extra ones`, () => {
      expect(features(code)).toEqual(features('en'))
    })

    for (const feature of features('en')) {
      it(`${code}/${feature}.json has every English key and no extra ones`, () => {
        expect(keys(messages[code]?.[feature] ?? {}).sort()).toEqual(keys(messages.en?.[feature] ?? {}).sort())
      })
    }
  }
})
