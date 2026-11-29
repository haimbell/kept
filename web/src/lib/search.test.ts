import { describe, expect, it } from 'vitest'
import type { SearchHit } from '../api/search'
import { groupHits, highlight } from './search'

describe('highlight', () => {
  it('marks each query word, case-insensitively, and keeps the rest as text', () => {
    expect(highlight('Send audit evidence pack', 'AUDIT pack')).toEqual([
      { text: 'Send ', mark: false },
      { text: 'audit', mark: true },
      { text: ' evidence ', mark: false },
      { text: 'pack', mark: true },
    ])
  })

  it('treats the query as text, not a pattern', () => {
    expect(highlight('a+b (c)', '(c)')).toEqual([{ text: 'a+b ', mark: false }, { text: '(c)', mark: true }])
  })

  it('leaves text alone for an empty query', () => {
    expect(highlight('Hello', '  ')).toEqual([{ text: 'Hello', mark: false }])
  })
})

describe('groupHits', () => {
  const hit = (type: SearchHit['type'], id: string) => ({ type, id }) as SearchHit
  it('groups in the design order and drops empty groups', () => {
    const groups = groupHits([hit('task', '1'), hit('goal', '2'), hit('ticket', '3'), hit('task', '4')])
    expect(groups.map((g) => [g.type, g.hits.map((h) => h.id)])).toEqual([['goal', ['2']], ['task', ['1', '4']], ['ticket', ['3']]])
  })
})
