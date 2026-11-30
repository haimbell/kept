import { createRenderer, h, nextTick, type Component } from 'vue'
import { createI18n } from 'vue-i18n'
import { createMemoryHistory, createRouter } from 'vue-router'
import { localeFiles, mergeLocaleFiles } from '../i18n'

/**
 * A DOM-free mount for tests that need to click: Vue's own custom renderer over plain objects (the test environment
 * is node). Elements keep their tag, attributes and listeners; `find` matches by tag and class, `click` calls the
 * element's click listener. v-model works: set the node's value (or checked) and call its input (or change) listener.
 * Use render() from ./render for markup assertions.
 */
export interface TestNode {
  tag: string
  text: string
  attrs: Record<string, unknown>
  on: Record<string, (e: unknown) => void>
  children: TestNode[]
  parent: TestNode | null
}

// For v-model: its directives listen with addEventListener (several listeners may share an event), set value and
// checked as properties, read a select's options, and look for the focused element through getRootNode. focus() does nothing.
// v-show sets style.display, so every element has a style object.
const g = globalThis as unknown as Record<string, unknown>
g.Document ??= class {}
g.ShadowRoot ??= class {}
const node = (tag: string, text = ''): TestNode => {
  const n: TestNode = { tag, text, attrs: {}, on: {}, children: [], parent: null }
  return Object.assign(n, {
    options: [],
    style: {},
    addEventListener: (name: string, fn: (e: unknown) => void) => {
      const before = n.on[name]
      n.on[name] = before ? (e) => (before(e), fn(e)) : fn
    },
    removeEventListener: (name: string) => void delete n.on[name],
    getRootNode: () => ({}),
    focus: () => undefined,
  })
}

const { createApp } = createRenderer<TestNode, TestNode>({
  createElement: (tag) => node(tag),
  createText: (text) => node('#text', text),
  createComment: (text) => node('#comment', text),
  setText: (n, text) => void (n.text = text),
  setElementText: (n, text) => {
    n.children = text ? [Object.assign(node('#text', text), { parent: n })] : []
  },
  insert: (child, parent, anchor) => {
    if (child.parent) child.parent.children.splice(child.parent.children.indexOf(child), 1)
    const at = anchor ? parent.children.indexOf(anchor) : -1
    if (at < 0) parent.children.push(child)
    else parent.children.splice(at, 0, child)
    child.parent = parent
  },
  remove: (child) => {
    if (child.parent) child.parent.children.splice(child.parent.children.indexOf(child), 1)
    child.parent = null
  },
  parentNode: (n) => n.parent,
  nextSibling: (n) => (n.parent ? n.parent.children[n.parent.children.indexOf(n) + 1] ?? null : null),
  patchProp: (el, key, _prev, next) => {
    if (/^on[A-Z]/.test(key)) {
      const name = key.slice(2).toLowerCase()
      if (next) el.on[name] = next as (e: unknown) => void
      else delete el.on[name]
    } else if (next === null || next === undefined || next === false) delete el.attrs[key]
    else el.attrs[key] = next
  },
})

const all = (n: TestNode): TestNode[] => [n, ...n.children.flatMap(all)]
const classes = (n: TestNode) => {
  const c = n.attrs.class
  return typeof c === 'string' ? c.split(/\s+/) : []
}
export const textOf = (n: TestNode): string => (n.tag === '#text' ? n.text : n.children.map(textOf).join('')).replace(/\s+/g, ' ')

export async function mount(component: Component, props: Record<string, unknown>, path = '/today') {
  const root = node('root')
  const app = createApp({ render: () => h(component, props) })
  app.use(createI18n({ legacy: false, locale: 'en', fallbackLocale: 'en', messages: mergeLocaleFiles(localeFiles) }))
  const stub = { render: () => null }
  const router = createRouter({ history: createMemoryHistory(), routes: [
    { path: '/today', name: 'today', component: stub },
    { path: '/settings/constants', name: 'settings-constants', component: stub },
    { path: '/password', name: 'password', component: stub },
    { path: '/login', name: 'login', component: stub },
  ] })
  app.use(router)
  await router.push(path)
  app.mount(root)
  await nextTick()
  return {
    root,
    router,
    /** Elements with this tag (and class, if given), in document order. */
    find: (tag: string, cls?: string) => all(root).filter((n) => n.tag === tag && (!cls || classes(n).includes(cls))),
    async click(n: TestNode) {
      n.on.click?.({})
      await nextTick()
    },
    unmount: () => app.unmount(),
  }
}
