import { describe, expect, it } from 'vitest'
import type { ManagerDay, ManagerItem } from '../api/team'
import { groupLabel, managerEntries, titleLines } from './managerCalendar'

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
