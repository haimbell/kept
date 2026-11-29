import { nextTick, onBeforeUnmount, ref, watch } from 'vue'
import { nextMenuIndex } from '../lib/settingsMenu'

/**
 * A menu button's behaviour (WAI-ARIA menu button): Enter, Space or ↓ opens the menu on the first item, ↑ on the last;
 * ↑ ↓ Home End move between items; Escape closes and returns focus to the button; Tab or a click outside just closes.
 * Bind `button` and `menu` as template refs, `toggle` and `onButtonKey` on the button, `onMenuKey` on the menu.
 * Items are the menu's [role=menuitem], [role=menuitemcheckbox] and [role=menuitemradio] elements, with tabindex="-1".
 */
export function useMenuButton() {
  const open = ref(false)
  const button = ref<HTMLElement | null>(null)
  const menu = ref<HTMLElement | null>(null)

  const items = () => Array.from(menu.value?.querySelectorAll<HTMLElement>('[role^="menuitem"]') ?? [])
  async function show(focus: 'first' | 'last' = 'first') {
    open.value = true
    await nextTick()
    const list = items()
    list[focus === 'first' ? 0 : list.length - 1]?.focus()
  }
  function hide(returnFocus = false) {
    open.value = false
    if (returnFocus) button.value?.focus()
  }
  const toggle = () => (open.value ? hide() : void show())

  function onButtonKey(e: KeyboardEvent) {
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
      e.preventDefault()
      void show(e.key === 'ArrowDown' ? 'first' : 'last')
    }
  }
  function onMenuKey(e: KeyboardEvent) {
    if (e.key === 'Escape') {
      e.preventDefault()
      hide(true)
      return
    }
    if (e.key === 'Tab') {
      hide()
      return
    }
    const list = items()
    const next = nextMenuIndex(e.key, list.indexOf(document.activeElement as HTMLElement), list.length)
    if (next !== null) {
      e.preventDefault()
      list[next]?.focus()
    }
  }

  // A click anywhere outside the button and the menu closes it.
  function onPointer(e: PointerEvent) {
    const target = e.target as Node
    if (!menu.value?.contains(target) && !button.value?.contains(target)) hide()
  }
  watch(open, (now) => {
    if (now) document.addEventListener('pointerdown', onPointer)
    else document.removeEventListener('pointerdown', onPointer)
  })
  onBeforeUnmount(() => document.removeEventListener('pointerdown', onPointer))

  return { open, button, menu, show, hide, toggle, onButtonKey, onMenuKey }
}
