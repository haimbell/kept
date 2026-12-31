import type { Cleanup } from '../api/cleanup'
import { OFFSET } from './org'

const at = (date: string, time: string) => new Date(`${date}T${time}:00${OFFSET}`).toISOString()
const id = (n: number) => `01a22bdf-0000-7000-8000-0000000c1e${String(n).padStart(2, '0')}`

/**
 * Dana's cleanup on Tuesday 1 December: nine tasks past their deadline, some a week old, from the beta's usual mix of
 * sources; two Twenty tickets were already solved there, so Kept closed them without asking.
 */
export const cleanup: Cleanup = {
  timeZone: 'Asia/Jerusalem',
  tasks: [
    { id: id(1), title: 'Send the Q4 deal sheet to Fernhill', deadlineAt: at('2026-11-23', '17:00'), source: { provider: 'gmail', title: 'Re: Q4 deal sheet', url: 'https://mail.google.com/mail/u/0/#inbox/1', external: true } },
    { id: id(2), title: 'Ticket #5698 · Postback not firing for Ostra', deadlineAt: at('2026-11-24', '12:00'), source: { provider: 'twenty', title: '#5698', url: 'https://crm.example/tickets/5698', external: true } },
    { id: id(3), title: 'Reach out to Cipher Ads', deadlineAt: at('2026-11-26', '17:00'), source: null },
    { id: id(4), title: 'Review the new tracking links doc', deadlineAt: at('2026-11-26', '17:00'), source: { provider: 'confluence', title: 'Tracking links v2', url: 'https://halden.atlassian.net/wiki/1', external: true } },
    { id: id(5), title: 'Answer Lior about the SMS rates', deadlineAt: at('2026-11-27', '10:00'), source: { provider: 'slack', title: '#commercial', url: 'https://slack.com/archives/1', external: true } },
    { id: id(6), title: 'Monthly affiliate payout check', deadlineAt: at('2026-11-29', '17:00'), source: null },
    { id: id(7), title: 'Ticket #5741 · Wrong currency on the Quillon report', deadlineAt: at('2026-11-29', '14:00'), source: { provider: 'twenty', title: '#5741', url: 'https://crm.example/tickets/5741', external: true } },
    { id: id(8), title: 'Fix the broken landing link (KEPT-212)', deadlineAt: at('2026-11-30', '12:00'), source: { provider: 'jira', title: 'KEPT-212', url: 'https://halden.atlassian.net/browse/KEPT-212', external: true } },
    { id: id(9), title: 'Follow up: TrafficKnights contract', deadlineAt: at('2026-11-30', '17:00'), source: { provider: 'gmail', title: 'TrafficKnights contract', url: 'https://mail.google.com/mail/u/0/#inbox/2', external: true } },
  ],
  closed: [
    { id: id(10), title: 'Ticket #5712 · Login loop on the affiliate portal', source: { provider: 'twenty', title: '#5712', url: 'https://crm.example/tickets/5712', external: true } },
    { id: id(11), title: 'Ticket #5730 · Missing clicks on 26 Nov', source: { provider: 'twenty', title: '#5730', url: 'https://crm.example/tickets/5730', external: true } },
  ],
  days: ['2026-12-02', '2026-12-03', '2026-12-06', '2026-12-07', '2026-12-08'],
}
