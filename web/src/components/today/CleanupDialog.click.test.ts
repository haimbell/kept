import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { cleanupApi, type Cleanup } from '../../api/cleanup'
import { mount, textOf, type TestNode } from '../../test/mount'
import CleanupDialog from './CleanupDialog.vue'

const flush = () => new Promise((r) => setTimeout(r, 0))
beforeEach(() => vi.stubGlobal('window', { addEventListener: () => undefined, removeEventListener: () => undefined }))
afterEach(() => {
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

const data: Cleanup = {
  timeZone: 'UTC',
  tasks: [
    { id: 't1', title: 'Send the Q4 deal sheet', deadlineAt: '2026-11-23T17:00:00Z', source: null },
    { id: 't2', title: 'Reach out to Cipher Ads', deadlineAt: '2026-11-26T17:00:00Z', source: null },
    { id: 't3', title: 'Answer Lior about the SMS rates', deadlineAt: '2026-11-27T10:00:00Z', source: null },
  ],
  closed: [],
  days: ['2026-12-02', '2026-12-03', '2026-12-06'],
}

async function dialog() {
  vi.spyOn(cleanupApi, 'get').mockResolvedValue(data)
  const changed = vi.fn()
  const m = await mount(CleanupDialog, { onChanged: changed, onClose: () => undefined })
  await flush()
  const row = (title: string) => m.find('li', 'row').find((r) => textOf(r).includes(title))!
  const button = (within: TestNode, label: string) => {
    const all = (n: TestNode): TestNode[] => [n, ...n.children.flatMap(all)]
    return all(within).find((n) => n.tag === 'button' && textOf(n).trim() === label)!
  }
  return { m, changed, row, button }
}

describe('the morning cleanup', () => {
  it('saves one answer per picked task, with the day for the ones that go on, and leaves the rest', async () => {
    const apply = vi.spyOn(cleanupApi, 'apply').mockResolvedValue({ done: 1, moved: 1, waiting: 1, dropped: 0, skipped: 0 })
    const { m, row, button } = await dialog()
    await m.click(button(row('Q4 deal sheet'), 'Done'))
    await m.click(button(row('Cipher Ads'), 'Still on it'))
    await m.click(button(row('SMS rates'), 'Waiting on someone'))
    // Checking back on the first day offered instead of the default (the second).
    const days = (n: TestNode): TestNode[] => [...(n.tag === 'button' && n.attrs.class === 'day' ? [n] : []), ...n.children.flatMap(days)]
    await m.click(days(row('SMS rates'))[0]!)
    await m.click(m.find('button', 'pri')[0]!)
    await flush()
    expect(apply).toHaveBeenCalledWith([
      { taskId: 't1', answer: 'done', day: undefined },
      { taskId: 't2', answer: 'stillOn', day: '2026-12-02' },
      { taskId: 't3', answer: 'waiting', day: '2026-12-02' },
    ])
  })

  it('picking the same answer again clears it, so the task is skipped', async () => {
    const apply = vi.spyOn(cleanupApi, 'apply').mockResolvedValue({ done: 1, moved: 0, waiting: 0, dropped: 0, skipped: 2 })
    const { m, row, button } = await dialog()
    await m.click(button(row('Cipher Ads'), 'Not relevant'))
    await m.click(button(row('Cipher Ads'), 'Not relevant'))
    await m.click(button(row('Q4 deal sheet'), 'Done'))
    await m.click(m.find('button', 'pri')[0]!)
    await flush()
    expect(apply).toHaveBeenCalledWith([{ taskId: 't1', answer: 'done', day: undefined }])
  })

  it('tells Today how many are left when it closes after saving', async () => {
    vi.spyOn(cleanupApi, 'apply').mockResolvedValue({ done: 1, moved: 0, waiting: 0, dropped: 0, skipped: 2 })
    const { m, changed, row, button } = await dialog()
    await m.click(button(row('Q4 deal sheet'), 'Done'))
    await m.click(m.find('button', 'pri')[0]!)
    await flush()
    await m.click(m.find('button', 'pri')[0]!) // Back to Today
    expect(changed).toHaveBeenCalledWith(2)
  })
})
