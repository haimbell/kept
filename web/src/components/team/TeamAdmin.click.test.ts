import { afterEach, describe, expect, it, vi } from 'vitest'
import { teamApi, type Person } from '../../api/team'
import type { CurrentUser } from '../../api/auth'
import { currentUser } from '../../session'
import { mount, textOf } from '../../test/mount'
import TeamAdmin from './TeamAdmin.vue'

const flush = () => new Promise((r) => setTimeout(r, 0))
afterEach(() => {
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
  currentUser.value = null
})

const person = (id: string, name: string): Person => ({ id, name, email: `${id}@halden.example`, jobRole: null, access: 'member', teamIds: [] })

describe('TeamAdmin: reset password (clicks)', () => {
  it('resets someone else’s password after a confirm and shows the new one-time password once', async () => {
    currentUser.value = { id: 'dana', roles: ['admin'] } as CurrentUser
    vi.spyOn(teamApi, 'teams').mockResolvedValue([])
    vi.spyOn(teamApi, 'people').mockResolvedValue([person('dana', 'Dana Levi'), person('noa', 'Noa Peretz')])
    const reset = vi.spyOn(teamApi, 'resetPassword').mockResolvedValue({ temporaryPassword: 'kept-0123456789abcdef' })
    const confirm = vi.fn().mockReturnValueOnce(false).mockReturnValue(true)
    vi.stubGlobal('window', { confirm })
    const m = await mount(TeamAdmin, {})
    await flush()

    // Only Noa's row: your own password is changed from the profile menu.
    const buttons = () => m.find('button').filter((b) => textOf(b) === 'Reset password')
    expect(buttons()).toHaveLength(1)

    await m.click(buttons()[0]!)
    await flush()
    expect(confirm).toHaveBeenCalledWith("Reset Noa Peretz's password? Their current password stops working, and they set a new one when they next sign in.")
    expect(reset).not.toHaveBeenCalled()

    await m.click(buttons()[0]!)
    await flush()
    expect(reset).toHaveBeenCalledWith('noa')
    expect(textOf(m.root)).toContain('Noa Peretz can sign in with this new one-time password: kept-0123456789abcdef.')
  })
})
