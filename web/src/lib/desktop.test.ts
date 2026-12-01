import { describe, expect, it } from 'vitest'
import { desktopSystem } from './desktop'

describe('desktopSystem', () => {
  it('offers the app on Mac and Windows computers only', () => {
    expect(desktopSystem('Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 Version/18.0 Safari/605.1.15')).toBe('mac')
    expect(desktopSystem('Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131.0 Safari/537.36 Edg/131.0')).toBe('windows')
    // An iPad asks for the desktop site as a Mac, but has touch.
    expect(desktopSystem('Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 Version/18.0 Safari/605.1.15', true)).toBeNull()
    expect(desktopSystem('Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 Mobile/15E148')).toBeNull()
    expect(desktopSystem('Mozilla/5.0 (Linux; Android 15; Pixel 7) AppleWebKit/537.36 Chrome/131.0 Mobile Safari/537.36')).toBeNull()
    expect(desktopSystem('Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 Chrome/131.0 Safari/537.36')).toBeNull()
  })
})
