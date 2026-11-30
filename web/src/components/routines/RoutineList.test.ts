import { describe, expect, it } from 'vitest'
import type { Routine } from '../../api/routines'
import { render, text } from '../../test/render'
import RoutineList from './RoutineList.vue'

const routine = (over: Partial<Routine> = {}): Routine => ({
  id: 'r-1', title: 'Issue invoices to all clients', notes: null, cadence: 'monthly', dayOfMonth: 3, weekday: null, leadDays: 3, effortMinutes: 180,
  ownerEffortMinutes: null, state: 'active', ownerId: 'u-michael', owner: 'Michael', createdById: 'u-dana', from: 'Dana', canChange: true,
  nextDue: '2027-01-03', nextAppears: '2026-12-31',
  cycles: [
    { due: '2026-12-03', cycle: '2026-12-03', taskId: 't-2', outcome: 'done', deadlineAt: '2026-12-03T16:00:00Z', completedAt: '2026-12-02T10:00:00Z' },
    { due: '2026-11-03', cycle: '2026-11-03', taskId: 't-1', outcome: 'doneLate', deadlineAt: '2026-11-03T16:00:00Z', completedAt: '2026-11-04T10:00:00Z' },
  ],
  ...over,
})

describe('RoutineList', () => {
  it('shows a manager each routine of the person, how the latest cycles went, and pause and stop', async () => {
    const t = text(await render(RoutineList, { routines: [routine()], personName: 'Michael' }))
    expect(t).toContain('Issue invoices to all clients Running')
    expect(t).toContain('Every month by the 3rd · 3 hr each time · its task appears 3 days before')
    expect(t).toContain('Next due Sun, Jan 3 Dec · done Nov · done late')
    expect(t).toContain('Pause Stop')
    expect(t).not.toContain('From Dana')
  })

  it('says who it waits for, and that only its creator changes a routine given to you', async () => {
    const waiting = text(await render(RoutineList, { routines: [routine({ state: 'proposed', cycles: [] })], personName: 'Michael' }))
    expect(waiting).toContain('Waiting for Michael to accept')
    expect(waiting).toContain('No cycles yet')

    const mine = text(await render(RoutineList, { routines: [routine({ canChange: false })] }))
    expect(mine).toContain('From Dana')
    expect(mine).toContain('Only Dana or your manager can change it.')
    expect(mine).not.toContain('Pause')
  })

  it('speaks Hebrew', async () => {
    const t = text(await render(RoutineList, { routines: [routine({ cadence: 'weekly', dayOfMonth: null, weekday: 'thursday', leadDays: 1 })] }, 'he'))
    expect(t).toContain('כל שבוע עד יום חמישי')
    expect(t).toContain('המשימה מופיעה יום לפני')
    expect(t).toContain('השהה')
  })
})
