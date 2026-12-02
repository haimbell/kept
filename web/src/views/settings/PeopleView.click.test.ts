import { afterEach, describe, expect, it, vi } from 'vitest'
import type { CurrentUser } from '../../api/auth'
import { ApiError } from '../../api/http'
import { teamApi, type Invite, type Person } from '../../api/team'
import { currentUser } from '../../session'
import { mount, textOf, type TestNode } from '../../test/mount'
import PeopleView from './PeopleView.vue'

const flush = () => new Promise((r) => setTimeout(r, 0))
afterEach(() => {
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
  currentUser.value = null
})

const person = (id: string, name: string, lastActiveAt: string | null = '2026-12-01T08:00:00Z'): Person =>
  ({ id, name, email: `${id}@halden.example`, jobRole: null, access: 'member', teamIds: [], lastActiveAt })
const invite = (emailed: boolean, problem: Invite['problem'] = null): Invite =>
  ({ emailed, problem, link: 'https://kept.example/welcome?user=new&token=t', expiresAt: '2026-12-08T08:00:00Z' })
const type = (n: TestNode, value: string) => {
  ;(n as unknown as { value: string }).value = value
  n.on.input!({ target: n })
}

async function open(list: Person[]) {
  currentUser.value = { id: 'dana', roles: ['admin'] } as CurrentUser
  vi.spyOn(teamApi, 'teams').mockResolvedValue([])
  vi.spyOn(teamApi, 'people').mockResolvedValue(list)
  const m = await mount(PeopleView, {})
  await flush()
  const button = (label: string) => m.find('button').filter((b) => textOf(b).trim() === label)
  async function inviteSomeone(name: string, email: string) {
    const [n, e] = m.find('form')[0]!.children.flatMap(function all(c: TestNode): TestNode[] { return [c, ...c.children.flatMap(all)] }).filter((c) => c.tag === 'input')
    type(n!, name)
    type(e!, email)
    m.find('form')[0]!.on.submit!({ preventDefault() {} })
    await flush()
  }
  return { m, button, inviteSomeone }
}

describe('People and teams (clicks)', () => {
  it('invites someone: the email goes out and they are listed as invited', async () => {
    const add = vi.spyOn(teamApi, 'addPerson').mockResolvedValue({ person: person('yael', 'Yael Mizrahi', null), invite: invite(true) })
    const { m, inviteSomeone } = await open([person('dana', 'Dana Levi')])
    await inviteSomeone(' Yael Mizrahi ', 'yael@halden.example')
    expect(add).toHaveBeenCalledWith({ displayName: 'Yael Mizrahi', email: 'yael@halden.example', jobRole: null, access: 'member' })
    expect(textOf(m.root)).toContain('Invite sent to yael@halden.example.')
    // Emailed: no link to copy.
    expect(m.find('input').some((i) => i.attrs.id === 'invite-link')).toBe(false)
  })

  it('without email on this install, hands the admin the link to send themselves', async () => {
    vi.spyOn(teamApi, 'addPerson').mockResolvedValue({ person: person('yael', 'Yael Mizrahi', null), invite: invite(false, 'not-configured') })
    const writeText = vi.fn().mockResolvedValue(undefined)
    vi.stubGlobal('navigator', { clipboard: { writeText } })
    const { m, button, inviteSomeone } = await open([])
    await inviteSomeone('Yael Mizrahi', 'yael@halden.example')
    expect(textOf(m.root)).toContain("This install can't send email yet, so nothing was sent. Send Yael Mizrahi this link yourself.")
    expect(m.find('input').find((i) => i.attrs.id === 'invite-link')?.attrs.value).toBe('https://kept.example/welcome?user=new&token=t')
    await m.click(button('Copy link')[0]!)
    await flush()
    expect(writeText).toHaveBeenCalledWith('https://kept.example/welcome?user=new&token=t')
    expect(button('Copied')).toHaveLength(1)
  })

  it('says so when the email is taken', async () => {
    vi.spyOn(teamApi, 'addPerson').mockRejectedValue(new ApiError(400, { email: ['Someone already uses this email.'] }))
    const { m, inviteSomeone } = await open([])
    await inviteSomeone('Noa', 'noa@halden.example')
    expect(textOf(m.root)).toContain('Someone already uses this email.')
  })

  it('resends an invite to someone who hasn’t signed in, and resets the password of someone who has (not your own)', async () => {
    const again = vi.spyOn(teamApi, 'invite').mockResolvedValue(invite(true))
    const reset = vi.spyOn(teamApi, 'resetPassword').mockResolvedValue({ temporaryPassword: 'kept-0123456789abcdef' })
    vi.stubGlobal('window', { confirm: vi.fn().mockReturnValue(true) })
    const { m, button } = await open([person('dana', 'Dana Levi'), person('noa', 'Noa Peretz'), person('lior', 'Lior Ben-David', null)])

    expect(textOf(m.root)).toContain("3 people · 1 haven't signed in yet")
    expect(button('Resend invite')).toHaveLength(1)
    expect(button('Reset password')).toHaveLength(1)

    await m.click(button('Resend invite')[0]!)
    await flush()
    expect(again).toHaveBeenCalledWith('lior')
    expect(textOf(m.root)).toContain('New invite sent to lior@halden.example. The earlier link no longer works.')

    await m.click(button('Reset password')[0]!)
    await flush()
    expect(reset).toHaveBeenCalledWith('noa')
    expect(textOf(m.root)).toContain('Noa Peretz can sign in with this new one-time password: kept-0123456789abcdef.')
  })
})
