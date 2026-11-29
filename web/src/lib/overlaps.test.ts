import { describe, expect, it } from 'vitest'
import { createI18n } from 'vue-i18n'
import { localeFiles, mergeLocaleFiles } from '../i18n'
import type { Overlap } from '../api/plan'
import { overlapWhat } from './overlaps'

const i18n = createI18n({ legacy: false, locale: 'en', messages: mergeLocaleFiles(localeFiles) })
const t = i18n.global.t as unknown as Parameters<typeof overlapWhat>[1]
const o = (kind: Overlap['kind'], title = 'x'): Overlap => ({ kind, id: title, title, start: '', end: '' })

describe('overlapWhat', () => {
  it('names one thing, counts several of a kind, and calls a mix things', () => {
    expect(overlapWhat([o('meeting', 'Leadership sync')], t)).toBe('Leadership sync')
    expect(overlapWhat([o('block', 'Write the report')], t)).toBe('Write the report')
    expect(overlapWhat([o('leave', 'OOO')], t)).toBe('time off')
    expect(overlapWhat([o('meeting'), o('meeting')], t)).toBe('2 meetings')
    expect(overlapWhat([o('meeting'), o('leave'), o('block')], t)).toBe('3 things')
  })
})
