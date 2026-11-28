import { describe, expect, it } from 'vitest'
import { isServerPath, safeNext } from './next'

describe('safeNext', () => {
  it('keeps local paths with their query', () => {
    expect(safeNext('/api/oauth/authorize?client_id=abc&state=x%20y')).toBe('/api/oauth/authorize?client_id=abc&state=x%20y')
    expect(safeNext('/week')).toBe('/week')
    expect(safeNext(['/today', '/week'])).toBe('/today')
  })

  it('refuses other sites and anything that is not a plain path', () => {
    for (const bad of ['//evil.example', '/\\evil.example', 'https://evil.example/', 'javascript:alert(1)', 'week', '', '/a\nb', null, undefined, 42]) {
      expect(safeNext(bad)).toBeNull()
    }
  })

  it('knows which paths the server answers', () => {
    expect(isServerPath('/api/oauth/authorize?x=1')).toBe(true)
    expect(isServerPath('/settings/connections')).toBe(false)
  })
})
