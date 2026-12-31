import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { memberApi, type DoesntFit } from '../../api/member'
import { teamApi, type Person } from '../../api/team'
import { mount, textOf } from '../../test/mount'
import DoesntFitCard from './DoesntFitCard.vue'

const flush = () => new Promise((r) => setTimeout(r, 0))
const item: DoesntFit = {
  id: 'm-1', taskId: 't-1', title: 'Test the signup page', personId: 'p-tom', person: 'Tom', frame: 'thisWeek', frameEnd: '2026-12-06T23:00:00Z',
  reason: 'away', awayUntil: '2026-12-07', suggested: { start: '2026-12-07T08:00:00Z', end: '2026-12-07T08:20:00Z' }, timeZone: 'Europe/Malta', at: '2026-12-02T08:00:00Z',
}
const mounted: Array<{ unmount: () => void }> = []
const open = async (over: Partial<DoesntFit> = {}) => {
  const m = await mount(DoesntFitCard, { item: { ...item, ...over } })
  mounted.push(m)
  return m
}
const button = (m: Awaited<ReturnType<typeof open>>, label: string) => m.find('button').find((b) => textOf(b).trim() === label)!

describe('work you gave that does not fit in time (clicks)', () => {
  beforeEach(() => vi.stubGlobal('Element', class {}))
  afterEach(() => {
    for (const m of mounted.splice(0)) m.unmount()
    vi.restoreAllMocks()
    vi.unstubAllGlobals()
  })

  it('says why, and plans it at the suggested date', async () => {
    const answer = vi.spyOn(memberApi, 'answerDoesntFit').mockResolvedValue({ placed: [], stillDoesntFit: null })
    const m = await open()
    expect(textOf(m.root)).toMatch(/Tom is off until Monday, December 7, so it can't be done this week\./)
    const plan = m.find('button')[0]!
    expect(textOf(plan)).toMatch(/Plan it for Monday, December 7/)
    m.click(plan)
    await flush()
    expect(answer).toHaveBeenCalledWith('m-1', { answer: 'planThen' })
  })

  it('without a suggestion only another date or person is offered', async () => {
    const m = await open({ reason: 'noRoom', awayUntil: null, suggested: null, frame: 'today' })
    expect(textOf(m.root)).toContain('Tom has no room for it today.')
    expect(m.find('button').map((b) => textOf(b).trim())).toEqual(['Pick another date', 'Give it to someone else'])
  })

  it('offers everyone but the person who has it, and asks again when the choice does not work either', async () => {
    vi.spyOn(teamApi, 'people').mockResolvedValue([{ id: 'p-tom', name: 'Tom' }, { id: 'p-lea', name: 'Lea' }] as Person[])
    const answer = vi.spyOn(memberApi, 'answerDoesntFit').mockResolvedValue({
      placed: [], stillDoesntFit: { ...item, id: 'm-2', personId: 'p-lea', person: 'Lea', reason: 'noRoom', awayUntil: null, at: '2026-12-02T08:01:00Z' },
    })
    const m = await open()
    m.click(button(m, 'Give it to someone else'))
    await flush()
    expect(m.find('option').map((o) => textOf(o).trim())).toEqual(['Pick a person', 'Lea'])
    const who = Object.assign(m.find('select')[0]!, { options: [{ selected: true, value: 'p-lea' }] })
    who.on.change!({ target: who })
    m.find('form')[0]!.on.submit!({ preventDefault() {} })
    await flush()
    expect(answer).toHaveBeenCalledWith('m-1', { answer: 'giveTo', personId: 'p-lea' })
    expect(textOf(m.root)).toContain("That doesn't work either.")
    expect(textOf(m.root)).toContain('Lea has no room for it this week.')
  })
})
