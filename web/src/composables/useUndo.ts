import { ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { planApi, type UndoLeft, type UndoOffer, type UndoResult } from '../api/plan'

/** A short message after a change, with what you can do next (Undo, Every day instead, Open in calendar). */
export interface PlanToast {
  message: string
  actions: { label: string; run?: () => void; href?: string }[]
  error?: boolean
}

/**
 * The toast after a change to the plan, and Undo for it. The server puts back the change and everything it pushed aside
 * (POST /api/plan/changes/{id}/undo); what was moved by hand or started since stays, and the toast says so.
 */
export function useUndo(options: { reload: () => Promise<unknown> }) {
  const { t } = useI18n()
  const toast = ref<PlanToast | null>(null)
  const show = (message: string, actions: PlanToast['actions'] = [], error = false) => void (toast.value = { message, actions, error })
  const dismiss = () => void (toast.value = null)

  const name = (l: UndoLeft) => l.title ?? t(l.recurring ? 'planEdit.someRecurring' : 'planEdit.someTask')
  /** "Put back, with 2 other blocks. Write the report couldn't go back: its old time is taken." */
  function said(r: UndoResult): string {
    const subject = r.dropped ? t('planEdit.undoneAdd', { title: r.title ?? t('planEdit.someTask') }) : r.subjectBack ? t('planEdit.undone') : null
    const others = r.putBack > 0 ? t('planEdit.othersBack', { n: r.putBack }, r.putBack) : null
    const left = r.left.length > 2
      ? [t('planEdit.leftMany', { n: r.left.length }, r.left.length)]
      : r.left.map((l) => t(`planEdit.left.${l.why}`, { title: name(l) }))
    const parts = [subject, others, ...left].filter(Boolean)
    return parts.length ? parts.join(' ') : t('planEdit.undone')
  }

  async function undo(id: string, onlyPushed = false) {
    dismiss()
    let result: UndoResult
    try {
      result = await planApi.undoChange(id, onlyPushed)
    } catch {
      await options.reload().catch(() => undefined)
      return show(t('planEdit.undoFailed'), [], true)
    }
    await options.reload().catch(() => undefined)
    show(said(result))
  }

  /** Undo for a change, and, when the task had pushed other work aside earlier, putting only that back. */
  const actions = (offer: UndoOffer): PlanToast['actions'] => [
    ...(offer.earlierId ? [{ label: t('planEdit.putBackPushed', { n: offer.pushedEarlier }), run: () => void undo(offer.earlierId!, true) }] : []),
    { label: t('planEdit.undo'), run: () => void undo(offer.id) },
  ]
  /** The message, with how much else moved. */
  const withOthers = (message: string, offer?: UndoOffer | null) => (offer && offer.moved > 0 ? `${message} ${t('planEdit.othersMoved', { n: offer.moved }, offer.moved)}` : message)

  /** After an add: only when other work made room for it. */
  function added(title: string, offer?: UndoOffer | null) {
    if (offer && offer.moved > 0) show(withOthers(t('planEdit.added', { title }), offer), actions(offer))
  }
  function moved(title: string, offer?: UndoOffer | null) {
    if (offer) show(withOthers(t('planEdit.moved', { title }), offer), actions(offer))
  }

  return { toast, show, dismiss, actions, withOthers, added, moved, undo }
}
