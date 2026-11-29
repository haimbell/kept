import { describe, expect, it } from 'vitest'
import { newPolicy } from '../../api/policies'
import { templateForTeam, type ConstantTemplate, type PolicyTemplate, type TeamTemplate } from '../../api/templates'
import { render, text } from '../../test/render'
import ConstantSuggestions from './ConstantSuggestions.vue'
import PolicyTemplateGallery from './PolicyTemplateGallery.vue'
import TeamTemplates from './TeamTemplates.vue'

const policy = (over: Partial<PolicyTemplate> = {}): PolicyTemplate => ({
  key: 'key-client-email',
  name: 'Key client email',
  description: 'A key client waiting on a reply: within 2 business hours, 4 at the latest.',
  fields: { ...newPolicy(), name: 'Key client email', status: 'on', targetMinutes: 120, deadlineMinutes: 240, clientTier: 'Key' },
  applied: false,
  ...over,
})

const lunch: ConstantTemplate = { key: 'lunch', name: 'Lunch', durationMinutes: 45, days: ['monday', 'tuesday'], windowStart: '12:00', windowEnd: '14:00' }
const gym: ConstantTemplate = { key: 'gym', name: 'Gym', durationMinutes: 60, days: ['monday'], windowStart: null, windowEnd: null }

const team = (over: Partial<TeamTemplate> = {}): TeamTemplate => ({
  key: 'customer-success',
  name: 'Customer Success',
  description: 'Overhead is often 20%.',
  targetMin: 70,
  targetMax: 85,
  targetNote: 'Escalations come without notice.',
  recurring: [{ title: 'Client check-ins', minHours: 3, maxHours: 5 }, { title: 'Pipeline review', minHours: 1, maxHours: 1 }],
  constants: [lunch],
  policies: ['key-client-email'],
  ...over,
})

describe('templateForTeam', () => {
  const teams = [team({ key: 'sales', name: 'Sales' }), team(), team({ key: 'support', name: 'תמיכה' })]
  it('matches a team by the template name or key, in any case and either language', () => {
    expect(templateForTeam('Sales EMEA', teams)?.key).toBe('sales')
    expect(templateForTeam('customer success', teams)?.key).toBe('customer-success')
    expect(templateForTeam('צוות תמיכה', teams)?.key).toBe('support')
    expect(templateForTeam('Platform', teams)).toBeNull()
  })
})

describe('PolicyTemplateGallery', () => {
  it('shows each template with its timing, Add for new ones and Added for those already there', async () => {
    const html = await render(PolicyTemplateGallery, {
      templates: [policy(), policy({ key: 'slack-waiting', name: 'Slack message waiting', applied: true, fields: { ...newPolicy(), source: 'slack' } })],
      busyKey: null,
      canAdd: true,
    })
    const t = text(html)
    expect(t).toContain('Start from a template')
    expect(t).toContain('Key client email')
    expect(t).toContain('within 2 business hours')
    expect(t).toContain('Target 2 hr · deadline 4 hr')
    expect(t).toContain('Start from blank')
    expect(html).toContain('data-source="slack"')
    expect(t.match(/\bAdd\b/g)).toHaveLength(1)
    expect(t).toContain('Added')
  })

  it('tells a manager who is not an admin that only admins add', async () => {
    const t = text(await render(PolicyTemplateGallery, { templates: [policy()], busyKey: null, canAdd: false }))
    expect(t).toContain('Only an admin can add policies.')
    expect(t).not.toContain('Start from blank')
  })

  it('reads in Hebrew', async () => {
    const t = text(await render(PolicyTemplateGallery, { templates: [policy()], busyKey: null, canAdd: true }, 'he'))
    expect(t).toContain('להתחיל מתבנית')
    expect(t).toContain('הוספה')
  })
})

describe('ConstantSuggestions', () => {
  it('offers each suggestion in one line and marks what the person already keeps', async () => {
    const t = text(await render(ConstantSuggestions, { title: 'Common in Sales', suggestions: [lunch, gym], added: ['lunch'], busyKey: null }))
    expect(t).toContain('Common in Sales')
    expect(t).toContain('Lunch · 45 min · 12:00–14:00')
    expect(t).toContain('Gym · 1 hr · any time of day')
    expect(t).toContain('Added')
    expect(t.match(/\bAdd\b/g)).toHaveLength(1)
  })
})

describe('TeamTemplates', () => {
  it('shows recommended ranges with the reason and an Apply row per team, preselecting the matching template', async () => {
    const html = await render(TeamTemplates, {
      templates: [team({ key: 'engineering', name: 'Engineering', targetMin: 70, targetNote: 'Incidents arrive unplanned.' }), team()],
      teams: [{ id: 't1', name: 'Customer Success' }],
      canOrg: true,
      busy: false,
    })
    const t = text(html)
    expect(t).toContain('Recommended ranges by team type')
    expect(t).toContain('Engineering 70–85%')
    expect(t).toContain('Incidents arrive unplanned.')
    expect(t).toContain('Recurring: Client check-ins 3–5 h, Pipeline review 1 h')
    expect(t).toContain('Whole organisation')
    expect(html).toContain('data-team="t1"')
    // The Customer Success team gets its template; the organisation row starts on the first one.
    expect(html.match(/<option value="[^"]+"[^>]* selected>/g)?.map((o) => /value="([^"]+)"/.exec(o)?.[1])).toEqual(['customer-success', 'engineering'])
    expect(t).toContain('Apply template')
  })

  it('without teams, points at the whole organisation', async () => {
    const t = text(await render(TeamTemplates, { templates: [team()], teams: [], canOrg: true, busy: false }))
    expect(t).toContain('No teams yet')
  })
})
