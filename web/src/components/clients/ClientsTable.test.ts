import { describe, expect, it } from 'vitest'
import type { ClientRow, Tier } from '../../api/clients'
import { allOnPage, overridesCrm, tierTone, toggleOne, togglePage, toneVars } from '../../lib/clients'
import { render, text } from '../../test/render'
import ClientsTable from './ClientsTable.vue'
import TierChips from './TierChips.vue'

const tier = (name: string, colour: Tier['colour'], position: number): Tier => ({ id: `t-${name}`, name, colour, position, picks: 0, rules: 0, policies: 0, crm: 0, inUse: false })
const tiers: Tier[] = [tier('Key', 'accent', 0), tier('Standard', 'blue', 1), tier('Other', 'neutral', 2), tier('Partner', 'violet', 3)]

const row = (over: Partial<ClientRow> = {}): ClientRow => ({
  id: 'c-bright',
  name: 'Brightpath',
  domains: ['brightpath.example'],
  ownerId: null,
  ownerName: 'Tom Levi',
  contacts: 4,
  threads: 2,
  tier: 'Key',
  source: 'crm',
  keptTier: null,
  crmTier: 'Key',
  ruleTier: null,
  ...over,
})

const rows: ClientRow[] = [
  row(),
  row({ id: 'c-north', name: 'Northwind', domains: ['northwind.example'], ownerName: null, contacts: 1, threads: 0, tier: 'Standard', source: 'kept', keptTier: 'Standard', crmTier: 'Key' }),
  row({ id: 'c-lumen', name: 'Lumen Labs', domains: ['lumen.example'], contacts: 0, threads: 0, tier: null, source: 'none', crmTier: null }),
]

describe('client selection', () => {
  it('toggles one row and the whole page, keeping picks from other pages', () => {
    expect(toggleOne([], 'a')).toEqual(['a'])
    expect(toggleOne(['a', 'b'], 'a')).toEqual(['b'])
    expect(togglePage(['x'], ['a', 'b'])).toEqual(['x', 'a', 'b'])
    expect(togglePage(['x', 'a', 'b'], ['a', 'b'])).toEqual(['x'])
    expect(togglePage(['a'], ['a', 'b'])).toEqual(['a', 'b'])
    expect(allOnPage(['a', 'b'], ['a', 'b'])).toBe(true)
    expect(allOnPage([], [])).toBe(false)
  })

  it('colours tiers by their colour and notes a pick that overrides the CRM', () => {
    expect(tierTone(tiers, 'key')).toBe('accent')
    expect(tierTone(tiers, 'Gold')).toBe('neutral')
    expect(tierTone(tiers, null)).toBe('neutral')
    expect(toneVars('blue')['--t-bg']).toBe('var(--due-bg)')
    expect(overridesCrm(rows[1]!)).toBe(true)
    expect(overridesCrm(rows[0]!)).toBe(false)
  })
})

describe('TierChips', () => {
  it('renders a coloured segment per tier with the chosen one on', async () => {
    const html = await render(TierChips, { tiers, value: 'standard', label: 'Tier for Northwind' })
    expect(html).toContain('role="radiogroup"')
    expect(html.match(/role="radio"/g)).toHaveLength(4)
    expect(html).toMatch(/class="[^"]*\bon\b[^"]*"[^>]*data-tone="blue"[^>]*aria-checked="true"/)
    expect(html).toContain('data-tone="accent"')
    expect(html).toContain('data-tone="violet"')
    expect(html).toContain('--t-bg:var(--accent)')
    expect(text(html)).toContain('Partner')
  })
})

describe('ClientsTable', () => {
  it('shows each client compactly: domains, owner, counts, the tier in effect and where it came from', async () => {
    const html = await render(ClientsTable, { rows, tiers, selected: [] })
    const t = text(html)
    expect(t).toContain('Brightpath')
    expect(t).toContain('brightpath.example')
    expect(t).toContain('Tom Levi')
    expect(t).toContain('No owner')
    expect(t).toContain('4 contacts · 2 threads')
    expect(t).toContain('1 contact')
    expect(t).toContain('no contacts')
    expect(t).toContain('CRM field')
    expect(t).toContain('Chosen in Kept')
    expect(t).toContain('CRM says Key')
    expect(t).toContain("Use the CRM's")
    expect(t).not.toContain('selected')
    // The picker is on demand: no tier chips on any row until asked for.
    expect(html).not.toContain('role="radiogroup"')
    expect(t).toContain('Override')
    expect(t).toContain('Change')
    expect(t).toContain('Set a tier')
  })

  it('keeps a client without a tier quiet: no warning edge, just "No tier"', async () => {
    const html = await render(ClientsTable, { rows, tiers, selected: [] })
    const cls = (id: string) => new RegExp(`class="([^"]*)" data-id="${id}"`).exec(html)?.[1]?.split(' ').sort()
    expect(cls('c-lumen')).toEqual(['row'])
    expect(html).not.toMatch(/class="[^"]*untiered/)
    expect(html).not.toContain('data-source="none"')
    expect(html).toMatch(/data-no-tier[^>]*>No tier</)
  })

  it('with rows selected, offers to set the tier for all of them and marks them', async () => {
    const html = await render(ClientsTable, { rows, tiers, selected: ['c-bright', 'c-lumen'] })
    const t = text(html)
    expect(t).toContain('Set tier for 2 selected')
    expect(t).toContain('Clear their pick')
    const cls = (id: string) => new RegExp(`class="([^"]*)" data-id="${id}"`).exec(html)?.[1]?.split(' ').sort()
    expect(cls('c-bright')).toEqual(['row', 'sel'])
    expect(cls('c-lumen')).toEqual(['row', 'sel'])
    expect(cls('c-north')).toEqual(['row'])
    expect(html.match(/type="checkbox" checked/g)).toHaveLength(2)
    // Only the bulk bar has a picker.
    expect(html.match(/role="radiogroup"/g)).toHaveLength(1)
  })

  it('as search results, has no checkboxes', async () => {
    const html = await render(ClientsTable, { rows, tiers, selectable: false })
    expect(html).not.toContain('type="checkbox"')
  })

  it('reads right to left in Hebrew', async () => {
    const t = text(await render(ClientsTable, { rows, tiers, selected: ['c-bright'] }, 'he'))
    expect(t).toContain('הגדרת דרגה ל־1 שנבחרו')
    expect(t).toContain('נבחר ב־Kept')
    expect(t).toContain('ללא דרגה')
  })
})
