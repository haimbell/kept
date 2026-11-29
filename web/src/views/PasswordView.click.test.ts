import { afterEach, describe, expect, it, vi } from 'vitest'
import { authApi, type CurrentUser } from '../api/auth'
import { ApiError } from '../api/http'
import { currentUser } from '../session'
import { mount, textOf, type TestNode } from '../test/mount'
import PasswordView from './PasswordView.vue'

const flush = () => new Promise((r) => setTimeout(r, 0))
afterEach(() => {
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
  currentUser.value = null
})

const user = (mustChangePassword: boolean): CurrentUser => ({
  id: 'u', displayName: 'Noa Peretz', email: 'noa@halden.example', language: 'en', timeZone: 'Asia/Jerusalem', roles: ['member'],
  org: { id: 'o', name: 'Halden', mode: 'organisation' }, jobRole: null, teams: [],
  setup: { step: null, template: null, completedAt: null }, mustChangePassword,
})
const type = (n: TestNode, value: string) => {
  ;(n as unknown as { value: string }).value = value
  n.on.input!({ target: n })
}

async function open(mustChange: boolean) {
  currentUser.value = user(mustChange)
  // signedIn() sets the page language and direction.
  vi.stubGlobal('document', { documentElement: {} })
  const m = await mount(PasswordView, {}, '/settings/constants')
  const fill = (current: string, password: string, confirm = password) => {
    const [a, b, c] = m.find('input')
    type(a!, current)
    type(b!, password)
    type(c!, confirm)
  }
  const submit = async () => {
    m.find('form')[0]!.on.submit!({ preventDefault() {} })
    await flush()
  }
  return { m, fill, submit }
}

describe('PasswordView (clicks)', () => {
  it('after a one-time password: asks for their own, checks it, saves it and goes on into the app', async () => {
    const change = vi.spyOn(authApi, 'changePassword').mockResolvedValue(user(false))
    const { m, fill, submit } = await open(true)
    const t = textOf(m.root)
    expect(t).toContain('Set your own password')
    expect(t).toContain('One-time password')
    expect(m.find('button').map(textOf)).toEqual(['Save password', 'Sign out'])

    fill('kept-0123456789abcdef', 'short')
    await submit()
    expect(textOf(m.root)).toContain('Use at least 10 characters.')
    fill('kept-0123456789abcdef', 'my-own-long-password', 'my-own-long-passw0rd')
    await submit()
    expect(textOf(m.root)).toContain("The two new passwords don't match.")
    expect(change).not.toHaveBeenCalled()

    fill('kept-0123456789abcdef', 'my-own-long-password')
    await submit()
    expect(change).toHaveBeenCalledWith('kept-0123456789abcdef', 'my-own-long-password')
    expect(currentUser.value?.mustChangePassword).toBe(false)
    expect(m.router.currentRoute.value.name).toBe('today')
  })

  it('says when the current password is wrong, and stays', async () => {
    vi.spyOn(authApi, 'changePassword').mockRejectedValue(new ApiError(400, { currentPassword: ['Incorrect password.'] }))
    const { m, fill, submit } = await open(true)
    fill('kept-wrong', 'my-own-long-password')
    await submit()
    expect(textOf(m.root)).toContain("That isn't your current password.")
    expect(currentUser.value?.mustChangePassword).toBe(true)
    expect(m.router.currentRoute.value.name).toBe('settings-constants')
  })

  it('from the profile menu: the current password, and Cancel instead of Sign out', async () => {
    const { m } = await open(false)
    const t = textOf(m.root)
    expect(t).toContain('Change password')
    expect(t).toContain('Current password')
    expect(t).not.toContain('one-time')
    expect(m.find('button').map(textOf)).toEqual(['Save password'])
    expect(m.find('a').map(textOf)).toContain('Cancel')
  })
})
