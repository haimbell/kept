/**
 * What the server sends instead of the title of someone else's private task (one that came from their personal
 * Google account): only that it is personal, busy time. Shown in the UI language.
 */
export const PRIVATE_TITLE = 'Personal · busy'

export function shownTitle(title: string | null | undefined, t: (key: string) => string): string {
  return title === PRIVATE_TITLE ? t('common.privateBusy') : (title ?? '')
}
