import { describe, expect, it } from 'vitest'
import { appPath, deviceLabel, iosVersion, keyBytes, pushBlock, slackNote, type PushEnvironment } from './push'

const chromeMac = 'Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/141.0.0.0 Safari/537.36'
const iphone = (v: string) => `Mozilla/5.0 (iPhone; CPU iPhone OS ${v} like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Mobile/15E148 Safari/604.1`
const env = (over: Partial<PushEnvironment> = {}): PushEnvironment => ({
  secure: true, userAgent: chromeMac, standalone: false, hasServiceWorker: true, hasPushManager: true, hasNotification: true, ...over,
})

describe('pushBlock', () => {
  it('works in a desktop browser over HTTPS or localhost', () => {
    expect(pushBlock(env())).toBeNull()
  })

  it('needs a secure context', () => {
    expect(pushBlock(env({ secure: false }))).toBe('insecure')
  })

  it('on iPhone, needs iOS 16.4 and Kept on the Home Screen', () => {
    expect(pushBlock(env({ userAgent: iphone('16_3') }))).toBe('iosTooOld')
    expect(pushBlock(env({ userAgent: iphone('17_5'), hasPushManager: false }))).toBe('iosNotInstalled')
    expect(pushBlock(env({ userAgent: iphone('17_5'), standalone: true }))).toBeNull()
  })

  it('says so when the browser has no push at all', () => {
    expect(pushBlock(env({ hasPushManager: false }))).toBe('unsupported')
  })
})

describe('iosVersion', () => {
  it('reads iPhone and iPad versions, and an iPad that says Macintosh', () => {
    expect(iosVersion(iphone('16_4'))).toBe(16.04)
    expect(iosVersion(chromeMac)).toBeNull()
    expect(iosVersion('Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.2 Safari/605.1.15', true)).toBe(17.02)
  })
})

describe('deviceLabel', () => {
  it('names the browser and the system', () => {
    expect(deviceLabel(chromeMac)).toBe('Chrome on macOS')
    expect(deviceLabel(iphone('17_5'))).toBe('Safari on iPhone')
    expect(deviceLabel('Mozilla/5.0 (X11; Linux x86_64; rv:140.0) Gecko/20100101 Firefox/140.0')).toBe('Firefox on Linux')
    expect(deviceLabel('Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/141.0.0.0 Safari/537.36 Edg/141.0.0.0')).toBe('Edge on Windows')
    expect(deviceLabel('Mozilla/5.0 (Linux; Android 15) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/141.0.0.0 Mobile Safari/537.36')).toBe('Chrome on Android')
  })
})

describe('keyBytes', () => {
  it('decodes base64url without padding', () => {
    expect([...keyBytes('BAEC_w')]).toEqual([4, 1, 2, 255])
  })
})

describe('appPath', () => {
  it('follows only paths inside the app', () => {
    expect(appPath('/today?attention=a:1')).toBe('/today?attention=a:1')
    expect(appPath('//evil.example.com')).toBeNull()
    expect(appPath('https://evil.example.com')).toBeNull()
    expect(appPath(42)).toBeNull()
  })
})

describe('slackNote', () => {
  it('says what Slack DMs still need, in order: the bot, the person\'s Slack, a public address for the buttons', () => {
    expect(slackNote({ bot: false, connected: true, interactive: false })).toBe('noBot')
    expect(slackNote({ bot: true, connected: false, interactive: true })).toBe('notConnected')
    expect(slackNote({ bot: true, connected: true, interactive: false })).toBe('notReachable')
    expect(slackNote({ bot: true, connected: true, interactive: true })).toBeNull()
  })
})
