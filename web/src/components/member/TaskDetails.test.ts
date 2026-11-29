import { describe, expect, it, vi } from 'vitest'
import type { SourceContent, TaskPanel } from '../../api/member'
import { dayAt } from '../../test/fixtures'
import { render, text } from '../../test/render'
import ItemNotes from './ItemNotes.vue'
import TaskDetailSections from './TaskDetailSections.vue'


function panel(over: Partial<TaskPanel> = {}): TaskPanel {
  return {
    id: 't1', title: 'Reply to Lina · Brightpath', notes: null, status: 'open', timeClass: 'deadlineBound', horizon: 'thisWeek', rank: 80, tags: [],
    sources: [], trigger: null, policy: null, targetAt: null, deadlineAt: null, windowEnd: null, commitment: null, effortSeconds: null,
    managerEffortSeconds: null, hintEffortSeconds: null, effectiveEffortSeconds: 1200, remainingMinutes: 20, minBlockMinutes: 20, splittable: false,
    context: null, planned: [], why: null, history: [], startedAt: null, mine: true, canEdit: true, recapAvailable: false,
    client: null, links: [], people: [], detailsAvailable: false, ...over,
  } as TaskPanel
}

const email: SourceContent = {
  provider: 'gmail', kind: 'email', status: 'live', title: 'Question about the new pricing tiers', state: null, from: 'Lina Park <lina@brightpath.example>',
  at: dayAt('09:40'), text: 'Does the Growth tier still include SSO?', url: 'https://mail.google.com/x', channel: null, labels: null, assignees: null,
  review: null, reviewers: null, replies: 2, fields: null,
}
const pr: SourceContent = {
  ...email, provider: 'github', kind: 'pullRequest', title: 'Add the partner tier · halden/pricing-api#142', state: 'open', from: 'Oren Shalev (@oren)',
  text: 'Adds partner to the tiers.', url: 'https://github.com/halden/pricing-api/pull/142', labels: ['pricing'], assignees: ['Oren Shalev (@oren)'],
  review: 'changesRequested', replies: null,
}
const rich = panel({
  notes: 'Ask about the SSO add-on.',
  client: { name: 'Brightpath', domain: 'brightpath.example', tier: 'Key account', tierSource: 'crm', ownerName: 'Maya Cohen', lastContactAt: dayAt('09:40'), url: 'https://app.twenty.com/object/company/c1', contact: 'Lina Park <lina@brightpath.example>' },
  links: [{ provider: 'gmail', label: 'Question about the new pricing tiers', url: 'https://mail.google.com/x' }, { provider: 'twenty', label: 'Brightpath', url: 'https://app.twenty.com/object/company/c1' }],
  people: [{ role: 'from', name: 'Lina Park', detail: 'lina@brightpath.example' }, { role: 'waiting', name: 'Lina Park', detail: null }, { role: 'assignee', name: 'Maya Cohen', detail: null }],
})
const props = (p: TaskPanel, sources: SourceContent[] | null = null, loading = false) => ({ panel: p, sources, loading, timeZone: 'UTC' })

describe('task detail sections', () => {
  it('show what each source says, the client, every link and the people, in English', async () => {
    const html = await render(TaskDetailSections, props(rich, [email, pr]))
    const t = text(html)
    for (const s of ['what', 'client', 'links', 'people', 'notes']) expect(html).toContain(`data-section="${s}"`)
    expect(t).toContain('Does the Growth tier still include SSO?')
    expect(t).toContain('From Lina Park <lina@brightpath.example>')
    expect(t).toContain('2 replies')
    expect(t).toContain('Changes requested')
    expect(t).toContain('Key account · from the CRM')
    expect(t).toContain('Open in Twenty')
    expect(t).toContain('Waiting on you Lina Park')
    expect(html).toContain('href="https://github.com/halden/pricing-api/pull/142"')
    expect(t).not.toContain('Kept has nothing more')
  })

  it('show sample links as a "Sample · no real link" chip, never a link', async () => {
    const link = 'https://sample.kept.invalid/gmail/thread/smp-1'
    const sample = panel({
      client: { ...rich.client!, url: 'https://sample.kept.invalid/twenty/company/c1' },
      links: [{ provider: 'gmail', label: 'Question about the new pricing tiers', url: link }],
    })
    const html = await render(TaskDetailSections, props(sample, [{ ...email, url: link }]))
    expect(html).not.toContain('sample.kept.invalid')
    expect(text(html)).toContain('Question about the new pricing tiers · Sample · no real link')
    expect(html.match(/data-sample-link="true"/g)).toHaveLength(3)
  })

  it('show nothing but a plain line when there is nothing, and leave out empty sections', async () => {
    const html = await render(TaskDetailSections, props(panel()))
    expect(html).not.toContain('data-section="what"')
    expect(html).not.toContain('data-section="client"')
    expect(text(html)).toContain('Kept has nothing more on this task than its title')
  })

  it('say plainly when a source failed or only the kept line is there', async () => {
    const t = text(await render(TaskDetailSections, props(panel(), [{ ...email, status: 'failed' }, { ...pr, status: 'stored' }])))
    expect(t).toContain("Couldn't load from Gmail. Open it there.")
    expect(t).toContain('What Kept keeps. Open it in GitHub for the rest.')
  })

  it('show a loading line while the sources are read', async () => {
    expect(text(await render(TaskDetailSections, props(rich, null, true)))).toContain('Reading it from Gmail')
  })

  it('read in Hebrew', async () => {
    const t = text(await render(TaskDetailSections, props(rich, [email, pr]), 'he'))
    expect(t).toContain('לקוח')
    expect(t).toContain('קישורים')
    expect(t).toContain('מחכה לך')
    expect(t).toContain('התבקשו שינויים')
    expect(t).toContain('פתיחה ב-Twenty')
  })
})

describe('notes on recurring work and constants', () => {
  it('in Hebrew too', async () => {
    expect(text(await render(ItemNotes, { kind: 'recurring', note: null, link: null, save: vi.fn() }, 'he'))).toContain('אין פרטים עדיין')
  })

  it('show the note and the link when there are', async () => {
    const html = await render(ItemNotes, { kind: 'constant', note: 'Spin class', link: 'https://gym.example', save: vi.fn() })
    expect(text(html)).toContain('Spin class')
    expect(html).toContain('href="https://gym.example"')
  })
})
