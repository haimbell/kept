import type { DayView } from '../api/plan'
import { allDayEvents, blocksDay } from './allDay'
import { formatMinutes, formatTime } from './time'

type Translate = (key: string, values: Record<string, unknown>, plural: number) => string

/**
 * Today written for listening: short sentences, times said naturally, no ids or links. The browser's own speech
 * engine reads it in the person's language (plan: Voice). A provider voice can replace speak() later.
 */
export function daySpeech(day: DayView, t: Translate, locale: string, now: string | null): string {
  const time = (i: string) => formatTime(i, day.timeZone, locale)
  const from = now ? Date.parse(now) : Number.NEGATIVE_INFINITY
  const lines: { at: number; text: string }[] = [
    ...day.events.filter((e) => !e.allDay && Date.parse(e.end) > from).map((e) => ({
      at: Date.parse(e.start),
      text: t(e.audience === 'client' ? 'today.speech.clientMeeting' : 'today.speech.meeting', { time: time(e.start), title: e.title }, 1),
    })),
    ...day.blocks.filter((b) => (b.task || b.recurring) && Date.parse(b.end) > from).map((b) => ({
      at: Date.parse(b.start),
      text: b.task?.deadlineAt && b.blockType === 'deadline'
        ? t('today.speech.deadline', { time: time(b.start), title: b.task.title, due: time(b.task.deadlineAt) }, 1)
        : t('today.speech.block', { time: time(b.start), title: b.task?.title ?? b.recurring?.title ?? '', duration: formatMinutes((Date.parse(b.end) - Date.parse(b.start)) / 60_000, locale) }, 1),
    })),
  ].sort((a, b) => a.at - b.at)

  const intro = lines.length === 0 ? t('today.speech.empty', {}, 1) : t('today.speech.intro', { count: lines.length }, lines.length)
  const allDay = allDayEvents(day).map((e) => t(blocksDay(e) ? 'today.speech.offAllDay' : 'today.speech.allDay', { title: e.title }, 1))
  const free = day.summary.freeMinutes > 0 ? t('today.speech.free', { duration: formatMinutes(day.summary.freeMinutes, locale) }, 1) : ''
  return [intro, ...allDay, ...lines.map((l) => l.text), free].filter(Boolean).join(' ')
}

const speechLocales: Record<string, string> = { en: 'en-US', he: 'he-IL' }

export function canSpeak(): boolean {
  return typeof window !== 'undefined' && 'speechSynthesis' in window
}

/** Reads text aloud with the browser's speech, in the UI language. Calling it while speaking stops instead. */
export function speak(text: string, locale: string): 'started' | 'stopped' | 'unavailable' {
  if (!canSpeak()) return 'unavailable'
  const synth = window.speechSynthesis
  if (synth.speaking) {
    synth.cancel()
    return 'stopped'
  }
  const utterance = new SpeechSynthesisUtterance(text)
  const lang = speechLocales[locale] ?? locale
  utterance.lang = lang
  const voice = synth.getVoices().find((v) => v.lang === lang) ?? synth.getVoices().find((v) => v.lang.startsWith(locale))
  if (voice) utterance.voice = voice
  synth.speak(utterance)
  return 'started'
}
