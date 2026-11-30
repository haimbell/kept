import { defineComponent, h } from 'vue'
import { describe, expect, it } from 'vitest'
import type { AttentionList, AttentionTask } from '../../api/member'
import type { Routine } from '../../api/routines'
import { attentionEntries, useAttention } from '../../composables/useAttention'
import { render, text } from '../../test/render'
import AttentionStrip from './AttentionStrip.vue'

const task = (id: string, title: string): AttentionTask => ({
  id, title, horizon: 'thisWeek', rank: 2, tags: [], effectiveEffortSeconds: 3600, managerEffortSeconds: 5400, targetAt: null, deadlineAt: null, trigger: null, policy: null,
})
const list = (over: Partial<AttentionList> = {}): AttentionList => ({
  unassigned: [{ task: task('m-1', 'Hooli migration'), fit: null }],
  toAccept: [{ task: task('t-1', 'Audit export'), from: 'Dana', fit: null }],
  missed: [{ commitmentId: 'c-1', task: task('t-2', 'Initech follow-up'), dueAt: '2026-11-28T14:00:00Z', fit: null }],
  team: [],
  handledToday: [{ taskId: 't-9', title: 'Globex invoice', kind: 'committed', at: '2026-11-29T07:00:00Z' }],
  routines: [],
  ...over,
})

const invoices: Routine = {
  id: 'r-1', title: 'Issue invoices to all clients', notes: null, cadence: 'monthly', dayOfMonth: 3, weekday: null, leadDays: 3, effortMinutes: 180,
  ownerEffortMinutes: null, state: 'proposed', ownerId: 'u-michael', owner: 'Michael', createdById: 'u-dana', from: 'Dana', canChange: false,
  nextDue: '2026-12-03', nextAppears: '2026-11-30', cycles: [],
}

// The strip with its state already loaded, as TodayView hands it over.
const withList = (l: AttentionList) => defineComponent({
  setup() {
    const a = useAttention()
    a.set(l)
    return () => h(AttentionStrip, { a })
  },
})

describe('attentionEntries', () => {
  it('lists missions, tasks to accept, missed commitments and team moves, keyed for the drawer', () => {
    expect(attentionEntries(list()).map((e) => [e.key, e.kind])).toEqual([['u:m-1', 'unassigned'], ['a:t-1', 'toAccept'], ['m:c-1', 'missed']])
    expect(attentionEntries(null)).toEqual([])
  })
})

describe('AttentionStrip', () => {
  it('says how many need the person and offers one button per item', async () => {
    const t = text(await render(withList(list()), {}))
    expect(t).toContain('3 need you before they fit into today')
    expect(t).toContain('Claim · Hooli migration')
    expect(t).toContain('Accept · Audit export (from Dana)')
    expect(t).toContain('Reschedule · Missed: Initech follow-up')
  })

  it('is singular for one, and folds the rest past three into one button', async () => {
    expect(text(await render(withList(list({ toAccept: [], missed: [] })), {}))).toContain('1 needs you before it fits into today')
    const many = list({ unassigned: ['a', 'b', 'c', 'd', 'e'].map((x) => ({ task: task(x, `Mission ${x}`), fit: null })) })
    const t = text(await render(withList(many), {}))
    expect(t).toContain('7 need you')
    expect(t).toContain('4 more')
    expect(t).not.toContain('Mission d')
  })

  it('is hidden when nothing needs the person', async () => {
    const html = await render(withList(list({ unassigned: [], toAccept: [], missed: [] })), {})
    expect(text(html)).toBe('')
  })

  it('opens the accept form for the one item named in ?attention=', async () => {
    const html = await render(withList(list()), {}, 'en', '/today?attention=a:t-1')
    const t = text(html)
    expect(html).toContain('role="dialog"')
    expect(t).toContain('Your estimate')
    // No time held or found for it: straight to when you'll do it.
    expect(t).toContain("Your estimate When you'll do it Accept Can't by then")
    expect(t).not.toContain('Hooli migration Not me')
    expect(t).not.toContain('Handled today')
  })

  it('opens every form and what was handled today for ?attention=all, even with nothing left', async () => {
    const all = text(await render(withList(list()), {}, 'en', '/today?attention=all'))
    expect(all).toContain('Take it')
    expect(all).toContain('What happened?')
    expect(all).toContain('Handled today')
    const none = text(await render(withList(list({ unassigned: [], toAccept: [], missed: [] })), {}, 'en', '/today?attention=all'))
    expect(none).toContain('Nothing needs you right now.')
    expect(none).toContain('Handled today')
  })

  it('asks to accept a routine from a manager once, with its due day and the manager\'s estimate', async () => {
    const withRoutine = list({ unassigned: [], missed: [], toAccept: [], routines: [invoices] })
    expect(attentionEntries(withRoutine).map((e) => [e.key, e.kind])).toEqual([['r:r-1', 'routine']])
    expect(text(await render(withList(withRoutine), {}))).toContain('Accept · Issue invoices to all clients (from Dana)')

    const form = text(await render(withList(withRoutine), {}, 'en', '/today?attention=r:r-1'))
    expect(form).toContain('To accept')
    expect(form).toContain('From Dana Routine Issue invoices to all clients')
    expect(form).toContain('Every month by the 3rd · its task appears 3 days before. Dana\'s estimate: 3 hr each time.')
    expect(form).toContain('First due Thu, Dec 3. Accept it once: after that each cycle\'s task goes straight into your plan.')
    expect(form).toContain('Your estimate Accept routine Decline')

    const he = text(await render(withList(withRoutine), {}, 'he', '/today?attention=r:r-1'))
    expect(he).toContain('כל חודש עד ה-3 בחודש · המשימה מופיעה 3 ימים לפני')
    expect(he).toContain('אשר שגרה')
  })

  it('speaks Hebrew', async () => {
    const t = text(await render(withList(list()), {}, 'he'))
    expect(t).toContain('3 צריכים אותך לפני שייכנסו להיום')
    expect(t).toContain('לקחת · Hooli migration')
  })
})
