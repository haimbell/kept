<script setup lang="ts">
import { computed, onMounted, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import type { Weekday } from '../../api/member'
import type { ConstantTemplate } from '../../api/templates'
import { locales, setLocale, type Locale } from '../../i18n'
import { useSetupWeek } from '../../composables/useSetupWeek'
import { formatMinutes } from '../../lib/time'
import { patternDays, teamLook } from '../../lib/setupWizard'
import Icon from '../Icon.vue'
import { currentUser } from '../../session'

/**
 * Wizard step "Your team & week" (design: Setup, "Your week"). Admins first pick what their own team does: a colourful
 * card per team template, which fills in the recurring work and shows the healthy load range and constants to
 * keep. In an organisation the pick becomes a real team the admin manages, named in a small field (the template's
 * team name to start); other teams get their own template later, in Capacity targets; its people are invited in People and teams. Solo, the pick
 * sets the organisation's range. Then the person's own working days (each person sets theirs), hours, time zone,
 * language and main recurring work.
 */
const props = defineProps<{ admin: boolean; template: string | null }>()
const { t, locale } = useI18n()
const solo = computed(() => currentUser.value?.org.mode === 'solo')
const week = useSetupWeek({ admin: props.admin, solo: solo.value })
const { form, teams, team, kept, addPolicies, teamName, errors } = week
const where = computed(() => t('setup.wizard.week.where', { settings: t('nav.admin'), tab: t('settings.people') }))

onMounted(() => week.load(props.template))
watch(() => form.language, (value, old) => {
  if (old && value !== old) setLocale(value as Locale)
})

const order: Weekday[] = ['sunday', 'monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday']
// 2026-11-29 is a Sunday: weekday names come from it.
const dayName = (d: Weekday, style: 'short' | 'long' = 'short') =>
  new Intl.DateTimeFormat(locale.value, { weekday: style, timeZone: 'UTC' }).format(new Date(Date.UTC(2026, 10, 29 + order.indexOf(d))))
const days = (list: Weekday[]) => new Intl.ListFormat(locale.value, { style: 'narrow', type: 'unit' }).format(order.filter((d) => list.includes(d)).map((d) => dayName(d)))
// Template constants land on the person's own working days: follow the days picked above, before they are saved.
const constantDays = (c: ConstantTemplate) => (c.dayPattern ? patternDays(c.dayPattern, form.days) : c.days)
const timeZones = computed(() => {
  const all = Intl.supportedValuesOf('timeZone')
  return all.includes(form.timeZone) ? all : [form.timeZone, ...all]
})

defineExpose({ save: week.save, template: () => team.value?.key ?? null })
</script>

<template>
  <div class="week">
    <div>
      <h1 class="h1">{{ admin ? t('setup.wizard.week.title') : t('setup.wizard.week.titleMember') }}</h1>
      <p class="muted lead">{{ t('setup.wizard.week.lead') }}</p>
    </div>

    <section v-if="admin && teams.length" class="teams" aria-labelledby="team-q">
      <p id="team-q" class="sec">{{ solo ? t('setup.wizard.week.teamSolo') : t('setup.wizard.week.team') }}</p>
      <p class="s">{{ solo ? t('setup.wizard.week.teamLeadSolo') : t('setup.wizard.week.teamLead') }}</p>
      <div class="cards" role="radiogroup" :aria-labelledby="'team-q'">
        <button v-for="(tm, i) in teams" :key="tm.key" type="button" role="radio" class="tcard" :class="[`tone-${teamLook(tm.key, i).tone}`, { on: team?.key === tm.key }]"
          :aria-checked="team?.key === tm.key" :data-team="tm.key" @click="week.pick(team?.key === tm.key ? null : tm.key)">
          <span class="ic" aria-hidden="true"><Icon :name="teamLook(tm.key, i).icon" /></span>
          <span class="tn">{{ tm.name }}</span>
          <span class="td">{{ tm.description }}</span>
        </button>
      </div>

      <div v-if="team" class="chosen" :class="`tone-${teamLook(team.key, teams.indexOf(team)).tone}`" data-chosen>
        <label v-if="!solo" class="field tname">{{ t('setup.wizard.week.teamName') }}
          <input v-model="teamName" name="teamName" maxlength="200" :placeholder="team.name" data-team-name />
          <small v-if="errors.teamName" class="error">{{ errors.teamName[0] }}</small>
        </label>
        <div class="target">
          <span class="chip">{{ t('setup.wizard.week.target', { min: team.targetMin, max: team.targetMax }) }}</span>
          <span v-if="team.targetNote" class="s">{{ team.targetNote }}</span>
        </div>
        <fieldset v-if="team.constants.length" class="consts">
          <legend class="s">{{ t('setup.wizard.week.constants') }}</legend>
          <label v-for="c in team.constants" :key="c.key" class="chk">
            <input v-model="kept[c.key]" type="checkbox" :name="`constant-${c.key}`" />
            <span><b>{{ c.name }}</b> · <span class="s">{{ c.windowStart && c.windowEnd
              ? t('setup.wizard.week.constantWindow', { duration: formatMinutes(c.durationMinutes, locale), days: days(constantDays(c)), from: c.windowStart, to: c.windowEnd })
              : t('setup.wizard.week.constantLine', { duration: formatMinutes(c.durationMinutes, locale), days: days(constantDays(c)) }) }}</span></span>
          </label>
        </fieldset>
        <label v-if="team.policies.length" class="chk"><input v-model="addPolicies" type="checkbox" name="policies" />{{ t('setup.wizard.week.policies') }}</label>
      </div>
      <p v-if="!solo" class="s later" data-teams-later>{{ t('setup.wizard.week.teamLater', { where }) }}</p>
    </section>

    <fieldset class="field">
      <legend>{{ t('setup.wizard.week.days') }}</legend>
      <p v-if="!solo" class="s hint" data-days-hint>{{ t('setup.wizard.week.daysHint') }}</p>
      <div class="days">
        <button v-for="d in order" :key="d" type="button" class="day" :class="{ on: form.days.includes(d) }" :aria-pressed="form.days.includes(d)" :aria-label="dayName(d, 'long')" @click="week.toggle(d)">{{ dayName(d) }}</button>
      </div>
      <small v-if="errors.days" class="error">{{ errors.days[0] }}</small>
    </fieldset>

    <div class="grid">
      <label class="field">{{ t('setup.wizard.week.start') }}<input v-model="form.start" type="time" required dir="ltr" /></label>
      <label class="field">{{ t('setup.wizard.week.end') }}<input v-model="form.end" type="time" required dir="ltr" /></label>
      <label class="field">{{ t('setup.wizard.week.timeZone') }}
        <select v-model="form.timeZone" dir="ltr"><option v-for="z in timeZones" :key="z" :value="z">{{ z }}</option></select>
      </label>
      <label class="field">{{ t('setup.wizard.week.language') }}
        <select v-model="form.language"><option v-for="l in locales" :key="l.code" :value="l.code">{{ l.name }}</option></select>
      </label>
    </div>
    <small v-if="errors.start" class="error">{{ errors.start[0] }}</small>
    <small v-if="errors.timeZone" class="error">{{ errors.timeZone[0] }}</small>

    <div class="field">
      <span>{{ t('setup.wizard.week.recurring') }} <span class="s">· {{ t('setup.wizard.week.recurringHint') }}</span></span>
      <div class="resp">
        <div v-for="(r, i) in form.recurring" :key="i" class="rr" data-recurring>
          <input v-model="r.title" class="n" maxlength="200" :aria-label="t('setup.wizard.week.recurringName')" :placeholder="t('setup.wizard.week.recurringName')" />
          <span class="rng">
            <input v-model.number="r.minHours" type="number" min="0" max="60" step="0.5" :aria-label="t('setup.wizard.week.from')" dir="ltr" />
            {{ t('setup.wizard.week.to') }}
            <input v-model.number="r.maxHours" type="number" min="0" max="60" step="0.5" :aria-label="t('setup.wizard.week.to')" dir="ltr" />
            {{ t('setup.wizard.week.hoursWeek') }}
          </span>
          <button class="btn sm" type="button" :aria-label="t('setup.wizard.week.remove', { name: r.title })" @click="week.removeRow(i)">×</button>
          <input v-model="r.note" class="note" maxlength="500" dir="auto" :aria-label="t('setup.wizard.week.recurringNote')" :placeholder="t('setup.wizard.week.recurringNote')" />
        </div>
        <div class="rr add">
          <button class="link" type="button" :disabled="form.recurring.length >= 10" @click="week.addRow"><Icon name="plus" /> {{ t('setup.wizard.week.addAnother') }}</button>
        </div>
        <fieldset v-if="team?.recurring.length" class="sug" data-recurring-suggestions>
          <legend class="s">{{ t('setup.wizard.week.recurringSuggested', { team: team.name }) }}</legend>
          <label v-for="r in team.recurring" :key="r.title" class="chk">
            <input type="checkbox" :checked="week.ticked(r.title)" :disabled="!week.ticked(r.title) && form.recurring.length >= 10" @change="week.toggleSuggestion(r)" />
            <span><b>{{ r.title }}</b> · <span class="s">{{ t('setup.wizard.week.recurringRange', { min: r.minHours, max: r.maxHours }) }}</span><span v-if="r.note" class="s d"> {{ r.note }}</span></span>
          </label>
        </fieldset>
      </div>
      <small v-if="errors.recurring" class="error">{{ errors.recurring[0] }}</small>
    </div>

    <div class="info" role="note">{{ t('setup.wizard.week.learning') }}</div>
  </div>
</template>

<style scoped>
.week { display: flex; flex-direction: column; gap: 22px; }
.lead { margin: 6px 0 0; }
.teams .sec { margin-block-start: 0; }
.later { margin-block: 10px 0; }
.hint { margin-block: 0 8px; }
.cards { display: grid; grid-template-columns: repeat(auto-fill, minmax(150px, 1fr)); gap: 10px; margin-block-start: 10px; }
.tcard {
  --tone-bg: var(--line-soft); --tone-fg: var(--ink-2);
  display: flex; flex-direction: column; align-items: flex-start; gap: 6px; padding: 12px; text-align: start;
  border: 1.5px solid var(--line); border-radius: var(--radius); background: var(--surface); color: var(--ink); font: inherit; cursor: pointer;
}
.tcard:hover { border-color: var(--tone-fg); }
.tcard.on { border-color: var(--tone-fg); background: var(--tone-bg); box-shadow: 0 0 0 3px var(--tone-bg); }
.ic { inline-size: 32px; block-size: 32px; border-radius: var(--radius-sm); display: inline-flex; align-items: center; justify-content: center; background: var(--tone-bg); color: var(--tone-fg); }
.tcard.on .ic { background: var(--tone-fg); color: #fff; }
.ic :deep(svg) { inline-size: 18px; block-size: 18px; }
.tn { font-weight: 600; }
.td { font-size: 12px; color: var(--muted); }
.tone-deadline { --tone-bg: var(--deadline-bg); --tone-fg: var(--deadline-line); }
.tone-risk { --tone-bg: var(--risk-bg); --tone-fg: var(--risk); }
.tone-client { --tone-bg: var(--client-bg); --tone-fg: var(--client-line); }
.tone-ok { --tone-bg: var(--ok-bg); --tone-fg: var(--ok-ink); }
.tone-strict { --tone-bg: var(--strict-bg); --tone-fg: var(--strict-ink); }
.tone-constant { --tone-bg: var(--constant-bg); --tone-fg: var(--constant-line); }
.tone-due { --tone-bg: var(--due-bg); --tone-fg: var(--due-ink); }
.chosen { margin-block-start: 12px; padding: 14px; border-radius: var(--radius); background: var(--tone-bg, var(--line-soft)); display: flex; flex-direction: column; gap: 10px; border-inline-start: 4px solid var(--tone-fg, var(--line-2)); }
.chosen .chip { background: var(--surface); color: var(--tone-fg); font-weight: 600; }
.tname { max-inline-size: 320px; }
.target { display: flex; flex-wrap: wrap; gap: 8px; align-items: center; }
.consts { border: 0; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 6px; }
.consts legend { margin-block-end: 6px; }
.chk { display: flex; gap: 8px; align-items: flex-start; font-size: 13px; }
.chk input { margin-block-start: 3px; }
.days { display: flex; flex-wrap: wrap; gap: 6px; }
.day { display: inline-flex; align-items: center; justify-content: center; min-inline-size: 52px; block-size: 36px; border-radius: var(--radius-sm); border: 1px solid var(--line-2); font: inherit; font-size: 13px; cursor: pointer; background: var(--surface); color: var(--ink); }
.day.on { background: var(--accent); color: #fff; border-color: var(--accent); }
.grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(180px, 1fr)); gap: 14px; }
.resp { display: flex; flex-direction: column; border: 1px solid var(--line); border-radius: 10px; overflow: hidden; }
.rr { display: flex; flex-wrap: wrap; align-items: center; gap: 12px; padding-block: 10px; padding-inline: 14px; border-block-start: 1px solid var(--line-soft); }
.rr:first-child { border-block-start: 0; }
.rr .note { flex: 1 1 100%; min-inline-size: 0; block-size: 30px; border: 1px solid var(--line-2); border-radius: 6px; padding-inline: 10px; font: inherit; font-size: 13px; }
.sug { border: 0; margin: 0; padding-block: 10px; padding-inline: 14px; border-block-start: 1px solid var(--line-soft); display: flex; flex-direction: column; gap: 6px; }
.sug .d { display: block; color: var(--muted); }
.rr .n { flex: 1 1 200px; min-inline-size: 0; block-size: 34px; border: 1px solid var(--line-2); border-radius: 6px; padding-inline: 10px; font: inherit; font-weight: 500; }
.rng { display: inline-flex; align-items: center; gap: 6px; font-size: 13px; color: var(--ink-2); font-weight: 400; }
.rng input { inline-size: 56px; block-size: 32px; border: 1px solid var(--line-2); border-radius: 6px; text-align: center; font: inherit; font-size: 13px; }
.add .link { margin: 0; display: inline-flex; align-items: center; gap: 6px; }
.add .link :deep(svg) { inline-size: 14px; block-size: 14px; }
.info { display: flex; gap: 10px; padding-block: 12px; padding-inline: 14px; border-radius: 10px; background: var(--deadline-bg); color: var(--due-ink); font-size: 13px; }
</style>
