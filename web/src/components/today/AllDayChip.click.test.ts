import { afterEach, describe, expect, it, vi } from 'vitest'
import { ApiError } from '../../api/http'
import { planApi } from '../../api/plan'
import { allDayEvent } from '../../test/fixtures'
import { mount, textOf } from '../../test/mount'
import AllDayChip from './AllDayChip.vue'

const flush = () => new Promise((r) => setTimeout(r, 0))
afterEach(() => vi.restoreAllMocks())

async function chip(over: Parameters<typeof allDayEvent>[0] = {}) {
  const changed = vi.fn()
  const m = await mount(AllDayChip, { event: allDayEvent(over), onChanged: changed })
  const item = (label: string) => m.find('button', 'mi').find((b) => textOf(b).trim() === label)!
  return { m, changed, item }
}

describe('changing whether an all-day event blocks the day', () => {
  it('"Blocks my day" on a note saves true and asks for a reload', async () => {
    const save = vi.spyOn(planApi, 'setEventBlocks').mockResolvedValue(undefined)
    const { m, changed, item } = await chip({ kind: 'note' })
    await m.click(item('Blocks my day'))
    await flush()
    expect(save).toHaveBeenCalledWith('a1', true)
    expect(changed).toHaveBeenCalledOnce()
  })

  it('"Use my calendar\'s setting" sends null', async () => {
    const save = vi.spyOn(planApi, 'setEventBlocks').mockResolvedValue(undefined)
    const { m, changed, item } = await chip({ kind: 'note', blocksOverride: false })
    await m.click(item("Use my calendar's setting"))
    await flush()
    expect(save).toHaveBeenCalledWith('a1', null)
    expect(changed).toHaveBeenCalledOnce()
  })

  it('picking the override already in place saves nothing', async () => {
    const save = vi.spyOn(planApi, 'setEventBlocks').mockResolvedValue(undefined)
    const { m, changed, item } = await chip({ kind: 'note', blocksOverride: false })
    await m.click(item("Doesn't block"))
    await flush()
    expect(save).not.toHaveBeenCalled()
    expect(changed).not.toHaveBeenCalled()
  })

  it('says so when it fails, and does not reload', async () => {
    vi.spyOn(planApi, 'setEventBlocks').mockRejectedValue(new ApiError(404))
    const { m, changed, item } = await chip()
    await m.click(item("Doesn't block"))
    await flush()
    expect(changed).not.toHaveBeenCalled()
    expect(m.find('span', 'ad-err').map(textOf)).toEqual(["Couldn't change that. Try again."])
  })
})
