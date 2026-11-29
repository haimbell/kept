<script setup lang="ts">
import { reactive, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { templateForTeam, type ApplyTeamTemplate, type TeamTemplate } from '../../api/templates'
import { rangeBar } from '../../lib/load'

/**
 * The Targets screen's templates: each kind of team with its recommended range and why, and an "Apply template"
 * row per team the caller can set (plus the whole organisation for admins). Applying is the parent's call.
 */
const props = defineProps<{ templates: TeamTemplate[]; teams: { id: string; name: string }[]; canOrg: boolean; busy: boolean }>()
const emit = defineEmits<{ apply: [key: string, body: ApplyTeamTemplate, label: string] }>()
const { t } = useI18n()

const band = (min: number, max: number) => rangeBar(null, { minPercent: min, maxPercent: max }).band!

interface Choice { key: string; recurring: boolean; policies: boolean }
const choices = reactive<Record<string, Choice>>({})
const ORG = 'org'
function init() {
  for (const team of props.teams) {
    choices[team.id] ??= { key: templateForTeam(team.name, props.templates)?.key ?? props.templates[0]?.key ?? '', recurring: false, policies: true }
  }
  choices[ORG] ??= { key: props.templates[0]?.key ?? '', recurring: false, policies: false }
  for (const c of Object.values(choices)) if (!c.key) c.key = props.templates[0]?.key ?? ''
}
init()
watch(() => [props.teams, props.templates], init)
const rows = () => [...props.teams.map((x) => ({ id: x.id, name: x.name })), ...(props.canOrg ? [{ id: ORG, name: t('templates.targets.org') }] : [])]
const picked = (id: string) => props.templates.find((x) => x.key === choices[id]?.key)

function apply(id: string, name: string) {
  const c = choices[id]
  if (!c?.key) return
  emit('apply', c.key, { teamId: id === ORG ? undefined : id, recurring: c.recurring, policies: c.policies }, name)
}
</script>

<template>
  <section class="card tt" :aria-label="t('templates.targets.title')">
    <p class="ch">{{ t('templates.targets.title') }}</p>
    <p class="s">{{ t('templates.targets.intro') }}</p>
    <div class="grid">
      <article v-for="x in templates" :key="x.key" class="kind" :data-key="x.key">
        <div class="k-head"><b>{{ x.name }}</b><span class="chip ok">{{ t('templates.targets.range', { min: x.targetMin, max: x.targetMax }) }}</span></div>
        <div class="rng" aria-hidden="true"><div class="ok" :style="band(x.targetMin, x.targetMax)"></div></div>
        <span class="why">{{ x.targetNote }}</span>
        <span class="s">{{ x.description }}</span>
        <span class="s">{{ t('templates.targets.recurringList', { items: x.recurring.map((r) => `${r.title} ${r.minHours === r.maxHours ? r.minHours : `${r.minHours}–${r.maxHours}`} h`).join(', ') }) }}</span>
      </article>
    </div>

    <p class="ch apply-h">{{ t('templates.targets.applyTitle') }}</p>
    <p class="s">{{ teams.length ? t('templates.targets.applyIntro') : t('templates.targets.noTeams') }}</p>
    <div v-for="row in rows()" :key="row.id" class="apply" :data-team="row.id">
      <b class="who">{{ row.name }}</b>
      <label class="field">{{ t('templates.targets.choose') }}
        <select v-model="choices[row.id]!.key">
          <option v-for="x in templates" :key="x.key" :value="x.key">{{ x.name }} · {{ t('templates.targets.range', { min: x.targetMin, max: x.targetMax }) }}</option>
        </select>
      </label>
      <label class="tog"><input v-model="choices[row.id]!.recurring" type="checkbox" />{{ t('templates.targets.recurring') }}</label>
      <label class="tog"><input v-model="choices[row.id]!.policies" type="checkbox" />{{ t('templates.targets.policiesToo') }}</label>
      <button class="btn sm pri" type="button" :disabled="busy || !choices[row.id]?.key" @click="apply(row.id, row.name)">{{ t('templates.targets.apply') }}</button>
      <span v-if="picked(row.id)" class="s why-row">{{ picked(row.id)!.targetNote }}</span>
    </div>
  </section>
</template>

<style scoped>
.tt { display: flex; flex-direction: column; gap: 10px; }
.tt > .ch, .tt > .s { margin: 0; }
.apply-h { margin-block-start: 10px !important; }
.grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(min(100%, 240px), 1fr)); gap: 12px; }
.kind { display: flex; flex-direction: column; gap: 6px; padding: 12px 14px; border-radius: var(--radius-sm); border: 1px solid var(--yes-line); background: var(--yes-bg); }
.k-head { display: flex; gap: 8px; align-items: center; justify-content: space-between; }
.why { font-size: 13px; color: var(--ok-ink); }
.rng { position: relative; block-size: 8px; border-radius: 4px; background: var(--surface); border: 1px solid var(--line-soft); }
.rng .ok { position: absolute; inset-block: 0; background: var(--yes-line); border-radius: 4px; }
.apply { display: flex; flex-wrap: wrap; gap: 10px 14px; align-items: flex-end; padding-block: 10px; border-block-start: 1px solid var(--line-soft); }
.who { flex: 0 1 160px; align-self: center; }
.apply .field select { block-size: 34px; min-inline-size: 200px; }
.tog { display: inline-flex; gap: 6px; align-items: center; font-size: 13px; padding-block-end: 8px; }
.why-row { flex-basis: 100%; margin: 0; }
</style>
