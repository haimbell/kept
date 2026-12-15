import { describe, expect, it } from 'vitest'
import type { Block, WorkState } from '../api/plan'
import type { ManagerDay, ManagerItem } from '../api/team'
import { groupBlocks, groupLabel, managerEntries, titleLines } from './managerCalendar'
import type { CalendarItem } from './planCalendar'

const at = (hhmm: string) => `2026-12-01T${hhmm}:00Z`
const task = (from: string, to: string, title: string, fromYou = false): ManagerItem => ({ kind: 'task', start: at(from), end: at(to), title, taskId: title, fromYou })
const day = (items: ManagerItem[]): ManagerDay =>
  ({ date: '2026-12-01', dayStart: at('00:00'), dayEnd: '2026-12-02T00:00:00Z', workingHours: [], items, constants: [], load: { date: '2026-12-01', percent: 0, workMinutes: 0, availableMinutes: 0, off: false } })
const count = (n: number) => `${n} tasks`

describe('managerEntries', () => {
  it('turns a run of short tasks back to back into one group and leaves longer work alone', () => {
    const e = managerEntries(day([
      task('09:00', '09:15', 'Follow up · Lumen'), task('09:15', '09:30', 'Follow up · Ostra'), task('09:32', '09:47', 'Follow up · Vela', true),
      task('10:00', '11:00', 'Find more SMS deals'),
    ]))
    const group = e.get(`group:${at('09:00')}`)!
    expect(group.group!.map((i) => i.title)).toEqual(['Follow up · Lumen', 'Follow up · Ostra', 'Follow up · Vela'])
    expect(group.item).toMatchObject({ start: at('09:00'), end: at('09:47'), fromYou: true, taskId: null })
    expect(groupLabel(group.group!, count)).toBe('3 tasks · Follow up')
    expect(e.get(`task:${at('10:00')}`)!.group).toBeNull()
  })

  it('groups two when one is a sliver, but not two readable half hours or a gap', () => {
    expect(managerEntries(day([task('10:00', '10:10', 'Reach out to Cipher'), task('10:10', '10:40', 'Netrefer catch-up')])).has(`group:${at('10:00')}`)).toBe(true)
    expect(managerEntries(day([task('10:00', '10:30', 'A'), task('10:30', '11:00', 'B')])).size).toBe(2)
    expect(managerEntries(day([task('09:00', '09:15', 'A'), task('09:30', '09:45', 'B'), task('10:00', '10:15', 'C')])).size).toBe(3)
  })

  it('labels a mixed group by count only, and fits at least one line of title', () => {
    expect(groupLabel([task('09:00', '09:15', 'Call Lumen'), task('09:15', '09:30', 'Email Ostra')], count)).toBe('2 tasks')
    expect(titleLines(10)).toBe(1)
    expect(titleLines(40)).toBe(2)
  })
})

describe('groupBlocks', () => {
  const block = (from: string, to: string, title: string, done = false, state?: WorkState): CalendarItem => {
    const b = {
      id: title, start: at(from), end: at(to), blockType: 'focus', pinned: false, part: 1, partCount: 1, recurring: null, state,
      task: { id: title, title, timeClass: 'flexible', horizon: 'today', rank: 50, tags: [], sources: [], targetAt: null, deadlineAt: null, context: null, effortSeconds: 900, goalId: null, done },
    } as Block
    return { key: `b:${title}`, variant: 'focus', start: b.start, end: b.end, source: { type: 'block', block: b } }
  }

  it('keeps done work out of a group of short tasks, so it shows as done', () => {
    const { items, groups } = groupBlocks([
      block('09:00', '09:15', 'Follow up · Lumen'), block('09:15', '09:30', 'Follow up · Ostra'), block('09:30', '09:45', 'Reply on #5743', true),
      block('09:45', '10:00', 'Follow up · Vela'),
    ])
    expect([...groups.values()].flat().map((b) => b.task!.title)).toEqual(['Follow up · Lumen', 'Follow up · Ostra'])
    expect(items.map((i) => i.key)).toEqual([`g:${at('09:00')}`, 'b:Reply on #5743', 'b:Follow up · Vela'])
    expect(groupBlocks([block('09:00', '09:15', 'A'), block('09:15', '09:30', 'B'), block('09:30', '09:45', 'C')]).groups.size).toBe(1)
  })

  it('on a manager\'s view, groups done tickets too, one state to a group', () => {
    const { items, groups } = groupBlocks([
      block('09:00', '09:15', 'Ticket A', true, 'done'), block('09:15', '09:30', 'Ticket B', true, 'done'), block('09:30', '09:45', 'Ticket C', true, 'done'),
      block('09:45', '10:00', 'Ticket D', false, 'started'), block('10:00', '10:15', 'Ticket E', false, 'started'), block('10:15', '10:30', 'Ticket F', false, 'started'),
      block('10:30', '10:45', 'Ticket G', false, 'notStarted'),
    ], { done: true })
    expect([...groups.values()].map((g) => g.map((b) => b.state))).toEqual([['done', 'done', 'done'], ['started', 'started', 'started']])
    expect(items.map((i) => i.key)).toEqual([`g:${at('09:00')}`, `g:${at('09:45')}`, 'b:Ticket G'])
  })
})
