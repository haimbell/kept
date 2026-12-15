import { afterEach, describe, expect, it, vi } from 'vitest'
import { closedForYouApi, type ClosedForYou as Closed } from '../../api/closedForYou'
import { mount, textOf } from '../../test/mount'
import ClosedForYou from './ClosedForYou.vue'

const flush = () => new Promise((r) => setTimeout(r, 0))
afterEach(() => vi.restoreAllMocks())

const items: Closed[] = [
  { id: 't1', title: 'CSV export for affiliate payouts', url: 'https://github.com/acme/api/pull/207', closedAs: 'merged', closedAt: '2026-12-01T07:05:00Z' },
  { id: 't2', title: 'Cap webhook retries', url: 'https://github.com/acme/api/issues/198', closedAs: 'completed', closedAt: '2026-12-01T07:05:00Z' },
]

async function line(list = items) {
  const changed = vi.fn()
  const open = vi.fn()
  const m = await mount(ClosedForYou, { items: list, onChanged: changed, onOpen: open })
  return { m, changed, open }
}

describe('Today: Closed for you (#192)', () => {
  it('is one line with the count until Show, then a title per task with Undo', async () => {
    const { m } = await line()
    const header = m.find('button', 'cy-h')[0]!
    expect(textOf(header)).toContain('Closed for you: 2 already done in GitHub')
    expect(textOf(header)).toContain('Show')
    expect(m.find('li')).toHaveLength(0)

    await m.click(header)
    expect(textOf(m.find('button', 'cy-h')[0]!)).toContain('Hide')
    const rows = m.find('li').map(textOf)
    expect(rows[0]).toContain('CSV export for affiliate payouts')
    expect(rows[0]).toContain('merged')
    expect(rows[1]).toContain('completed')
    expect(rows.every((r) => r.includes('Undo'))).toBe(true)
  })

  it('says it once for one task, and nothing at all when Kept closed nothing', async () => {
    expect(textOf((await line([items[0]!])).m.find('button', 'cy-h')[0]!)).toContain('Closed for you: 1 already done in GitHub')
    expect((await line([])).m.find('button')).toHaveLength(0)
  })

  it('Undo opens the task again and tells the day to reload; the title opens the task', async () => {
    const undo = vi.spyOn(closedForYouApi, 'undo').mockResolvedValue(undefined)
    const { m, changed, open } = await line()
    await m.click(m.find('button', 'cy-h')[0]!)
    await m.click(m.find('button', 'btn')[1]!)
    await flush()
    expect(undo).toHaveBeenCalledWith('t2')
    expect(changed).toHaveBeenCalledOnce()
    await m.click(m.find('button', 'cy-t')[0]!)
    expect(open).toHaveBeenCalledWith('t1')
  })

  it('says so when Undo fails, and the day stays as it is', async () => {
    vi.spyOn(closedForYouApi, 'undo').mockRejectedValue(new Error('API 404'))
    const { m, changed } = await line()
    await m.click(m.find('button', 'cy-h')[0]!)
    await m.click(m.find('button', 'btn')[0]!)
    await flush()
    expect(m.find('p', 'err').map(textOf)).toEqual(["Couldn't open it again. Try again."])
    expect(changed).not.toHaveBeenCalled()
  })
})
