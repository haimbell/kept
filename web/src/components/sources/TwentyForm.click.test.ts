import { describe, expect, it } from 'vitest'
import { reactive } from 'vue'
import type { TwentyInput } from '../../api/sources'
import { mount, textOf, type TestNode } from '../../test/mount'
import TwentyForm from './TwentyForm.vue'

const type = (n: TestNode, value: string) => {
  ;(n as unknown as { value: string }).value = value
  n.on.input!({ target: n })
}

describe('Twenty form: the link address', () => {
  it('sits right under the workspace address with its hint, is optional, and is what gets saved', async () => {
    const input = reactive<TwentyInput>({ baseUrl: 'http://twenty-server.twenty.svc.cluster.local:3000', linkUrl: '', apiKey: '', tierField: '' })
    const saved: TwentyInput[] = []
    const m = await mount(TwentyForm, { modelValue: input, onSave: () => saved.push({ ...input }) })

    const labels = m.find('label').map(textOf)
    expect(labels[0]).toContain('Workspace address')
    expect(labels[1]).toContain('Link address (optional)')
    expect(labels[1]).toContain('Only if Kept reaches Twenty at a different address than people do, for example an in-cluster service.')
    const link = m.find('input').find((i) => i.attrs['data-testid'] === 'twenty-link-url')!
    expect(m.find('input').indexOf(link)).toBe(1)
    expect(link.attrs.required).toBeUndefined()
    expect(link.attrs.type).toBe('url')

    type(link, 'https://crm.example.com')
    m.find('form')[0]!.on.submit!({ preventDefault() {} })
    expect(saved).toEqual([expect.objectContaining({ baseUrl: 'http://twenty-server.twenty.svc.cluster.local:3000', linkUrl: 'https://crm.example.com' })])
  })

  it("shows the server's error for the link address", async () => {
    const m = await mount(TwentyForm, { modelValue: { baseUrl: 'https://api.twenty.com', linkUrl: 'nope' }, errors: { linkUrl: ['Use the address people open Twenty at.'] } })
    expect(textOf(m.find('label')[1]!)).toContain('Use the address people open Twenty at.')
  })
})

describe('Twenty form: what counts as a client', () => {
  it('leaves out what Twenty added from email and calendar unless the admin ticks the box, and saves the choice', async () => {
    const input = reactive<TwentyInput>({ baseUrl: 'https://api.twenty.com', apiKey: 'k', includeAutoCreated: false })
    const saved: TwentyInput[] = []
    const m = await mount(TwentyForm, { modelValue: input, onSave: () => saved.push({ ...input }) })

    const box = m.find('input').find((i) => i.attrs['data-testid'] === 'twenty-auto-created')!
    expect(box.attrs.type).toBe('checkbox')
    expect(m.find('label').map(textOf).join(' ')).toContain('Count companies Twenty added from email and calendar as clients')
    expect(textOf(m.find('form')[0]!)).toContain('Contacts at a client company always count.')

    ;(box as unknown as { checked: boolean }).checked = true
    box.on.change!({ target: box })
    m.find('form')[0]!.on.submit!({ preventDefault() {} })
    expect(saved).toEqual([expect.objectContaining({ includeAutoCreated: true })])
  })
})
