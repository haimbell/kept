import { afterEach, describe, expect, it, vi } from 'vitest'
import { authApi, type CurrentUser } from '../api/auth'
import { ApiError } from '../api/http'
import { currentUser } from '../session'
import { mount, textOf, type TestNode } from '../test/mount'
import WelcomeView from './WelcomeView.vue'

const flush = () => new Promise((r) => setTimeout(r, 0))
afterEach(() => {
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
  currentUser.value = null
})

const type = (n: TestNode, value: string) => {
  ;(n as unknown as { value: string }).value = value
  n.on.input!({ target: n })
}
const lior = { id: 'lior', displayName: 'Lior Ben-David', language: 'en', setup: { step: null, template: null, completedAt: null }, mustChangePassword: false } as unknown as CurrentUser

describe('Welcome: an invite link (clicks)', () => {
  it('shows who is joining what, then sets the password and goes in', async () => {
    const info = vi.spyOn(authApi, 'invite').mockResolvedValue({ name: 'Lior Ben-David', email: 'lior@halden.example', org: 'Halden Group', sso: 'Google' })
    const accept = vi.spyOn(authApi, 'acceptInvite').mockResolvedValue(lior)
    vi.stubGlobal('document', { documentElement: {} })
    const m = await mount(WelcomeView, {}, '/login?user=lior&token=tok%2B1')
    await flush()
    expect(info).toHaveBeenCalledWith('lior', 'tok+1')
    expect(textOf(m.root)).toContain('Halden Group uses Kept')
    expect(textOf(m.root)).toContain('Continue with Google')

    const [, password, confirm] = m.find('input')
    type(password!, 'short')
    type(confirm!, 'short')
    m.find('form')[0]!.on.submit!({ preventDefault() {} })
    await flush()
    expect(textOf(m.root)).toContain('Use at least 10 characters.')
    expect(accept).not.toHaveBeenCalled()

    type(password!, 'a long enough password')
    type(confirm!, 'a long enough password')
    m.find('form')[0]!.on.submit!({ preventDefault() {} })
    await flush()
    expect(accept).toHaveBeenCalledWith('lior', 'tok+1', 'a long enough password')
    expect(currentUser.value?.id).toBe('lior')
    expect(m.router.currentRoute.value.name).toBe('today')
  })

  it('says a used or out-of-date link is gone and points to sign-in', async () => {
    vi.spyOn(authApi, 'invite').mockRejectedValue(new ApiError(410))
    const m = await mount(WelcomeView, {}, '/login?user=lior&token=old')
    await flush()
    expect(textOf(m.root)).toContain('This invite link was used already or is out of date.')
    expect(m.find('form')).toHaveLength(0)
  })
})
