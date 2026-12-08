<script setup lang="ts">
import { shownTitle } from '../lib/privateTitle'
import { computed, reactive, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { isAdmin } from '../api/auth'
import { ApiError } from '../api/http'
import { teamApi, type MemberLoad, type Mission, type Suggestion, type Team, type TeamLoad } from '../api/team'
import AssignWork from '../components/team/AssignWork.vue'
import WaitingReplies from '../components/team/WaitingReplies.vue'
import { dayBar, weekNumber, percent, rangeBar, statusChip } from '../lib/load'
import { addDays, formatMinutes, formatTime } from '../lib/time'
import { currentUser } from '../session'
import { useLive } from '../lib/live'

/**
 * Team (design: Team): each member's load per day and for the week against their expected range, moves past the
 * window, silent slips, who connected a mailbox and calendar and who Kept's notifications can't reach (none turned on,
 * or recent pushes failing); what is waiting for each member's reply (WaitingReplies); unassigned missions with
 * "suggest least loaded" and the manager's confirmation. Never the titles of anyone's own work.
 */
const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()

const teams = ref<Team[] | null>(null)
const data = ref<TeamLoad | null>(null)
const error = ref('')
const adding = ref(false)
/** Bumped on every load, so the waiting-for-a-reply section reloads with the table (after assigning work, too). */
const refreshed = ref(0)

// Everyone (team "all") is there for an admin and for anyone with more than one team, and opens first for them.
const everyone = computed(() => isAdmin(currentUser.value) || (teams.value?.length ?? 0) > 1)
const teamId = computed(() => (route.query.team as string | undefined) ?? (everyone.value ? 'all' : teams.value?.[0]?.id))
const start = computed(() => route.query.start as string | undefined)
const zone = computed(() => currentUser.value?.timeZone ?? 'UTC')

async function load() {
  error.value = ''
  try {
    teams.value ??= await teamApi.teams()
    if (!teamId.value) return
    data.value = await teamApi.load(teamId.value, start.value)
    refreshed.value++
  } catch {
    error.value = t('team.error')
  }
}
watch([teamId, start], load, { immediate: true })
// Anyone's change can move the team's load.
useLive(['plan', 'team', 'attention'], load)

function go(query: Record<string, string | undefined>) {
  void router.replace({ query: { ...route.query, ...query } })
}

const dayLabel = (date: string, width: 'short' | 'long' = 'short') =>
  new Intl.DateTimeFormat(locale.value, { weekday: width, timeZone: 'UTC' }).format(new Date(`${date}T00:00:00Z`))
const shortDate = (date: string) => new Intl.DateTimeFormat(locale.value, { day: 'numeric', month: 'short', timeZone: 'UTC' }).format(new Date(`${date}T00:00:00Z`))
const weekLine = computed(() => {
  const d = data.value
  if (!d || d.days.length === 0) return ''
  return t('team.week', { n: weekNumber(d.weekStart), range: `${shortDate(d.days[0]!)} – ${shortDate(d.days[d.days.length - 1]!)}` })
})
const pct = (v: number | null) => percent(v, locale.value)
const when = (iso: string) =>
  `${new Intl.DateTimeFormat(locale.value, { weekday: 'short', timeZone: zone.value }).format(new Date(iso))} ${formatTime(iso, zone.value, locale.value)}`

function rangeLine(m: MemberLoad) {
  const r = m.load.range
  if (!r) return t('team.noRange')
  const label = r.from === 'person' ? t('targets.level.person') : r.fromLabel
  return r.until
    ? t('team.rangeUntil', { label, min: r.minPercent, max: r.maxPercent, date: shortDate(r.until) })
    : t('team.rangeFrom', { label, min: r.minPercent, max: r.maxPercent })
}

const dayOf = (m: MemberLoad, date: string) => m.days.find((d) => d.date === date)
const chipOf = (m: MemberLoad) => statusChip(m.load)
const barOf = (m: MemberLoad) => rangeBar(m.load.percent, m.load.range)

const clientShare = computed(() => {
  const c = data.value?.stats.clientEmails
  if (!c) return null
  return {
    value: pct(Math.round((c.withinDeadline / c.total) * 100)),
    sub: c.tiers.map((x) => t('team.tierShare', { tier: x.tier, percent: pct(Math.round((x.withinDeadline / x.total) * 100)) })).join(' · '),
  }
})
const movedWithoutReason = computed(() => data.value?.moved.filter((m) => !m.reason).length ?? 0)

// Unassigned missions: the suggestion and the manager's pick, per mission.
interface MissionState {
  suggestion?: Suggestion
  pick?: string
  open?: boolean
  busy?: boolean
}
const missions = reactive<Record<string, MissionState>>({})
const state = (id: string): MissionState => (missions[id] ??= {})
const message = ref('')

function targetLine(m: Mission) {
  const end = m.targetAt ?? m.deadlineAt
  if (!end) return t('team.missions.noTarget')
  const minutes = Math.round((Date.parse(end) - Date.now()) / 60_000)
  return minutes <= 0 ? t('team.missions.pastTarget') : t('team.missions.toTarget', { time: formatMinutes(minutes, locale.value) })
}

async function suggest(m: Mission) {
  const s = state(m.id)
  s.busy = true
  message.value = ''
  try {
    s.suggestion = await teamApi.suggest(teamId.value!, m.id)
    s.pick = s.suggestion.suggested ?? s.suggestion.candidates[0]?.userId
    s.open = true
  } catch {
    message.value = t('team.error')
  } finally {
    s.busy = false
  }
}

async function assign(m: Mission) {
  const s = state(m.id)
  if (!s.pick) return
  s.busy = true
  try {
    await teamApi.assign(teamId.value!, m.id, s.pick)
    message.value = t('team.missions.assigned', { name: s.suggestion?.candidates.find((c) => c.userId === s.pick)?.name ?? '' })
    delete missions[m.id]
    await load()
  } catch (e) {
    const conflict = e instanceof ApiError && e.status === 409
    message.value = conflict ? t('team.missions.claimedMeanwhile') : t('team.error')
    if (conflict) await load()
  } finally {
    s.busy = false
  }
}

function suggestionLine(s: Suggestion) {
  const best = s.candidates.find((c) => c.userId === s.suggested)
  if (!best) return t('team.missions.nobodyFits')
  return t('team.missions.suggestion', { name: best.name, percent: pct(best.loadPercent), when: best.start ? when(best.start) : '' })
}

function pickLabel(s: MissionState) {
  const name = s.suggestion?.candidates.find((c) => c.userId === s.pick)?.name ?? ''
  return s.pick && s.pick === s.suggestion?.suggested ? t('team.missions.confirm', { name }) : t('team.missions.assign')
}

const pushChip = { reachable: 'ok', noDevice: 'warn', failing: 'warn' } as const
/** Who Kept's notifications don't reach, by name, for the note above the table. */
const unreachable = computed(() => data.value?.members.filter((m) => m.push !== 'reachable').map((m) => m.name) ?? [])
const names = (list: string[]) => new Intl.ListFormat(locale.value, { type: 'conjunction' }).format(list)

const people = computed(() => data.value?.members.map((m) => ({ id: m.userId, name: m.name, jobRole: m.jobRole })) ?? [])
</script>

<template>
  <div v-if="teams && teams.length === 0 && !everyone" class="card empty">{{ isAdmin(currentUser) ? t('team.noTeamsAdmin') : t('team.noTeams') }}</div>
  <template v-else>
    <div class="top">
      <h1 class="h1">{{ t('team.heading', { team: data ? data.team?.name ?? t('team.everyone') : '' }) }}</h1>
      <span class="muted">{{ weekLine }}</span>
      <div class="seg" role="group">
        <button type="button" :aria-label="t('team.prevWeek')" @click="data && go({ start: addDays(data.weekStart, -7) })"><span class="arr">‹</span></button>
        <button type="button" @click="go({ start: undefined })">{{ t('team.thisWeek') }}</button>
        <button type="button" :aria-label="t('team.nextWeek')" @click="data && go({ start: addDays(data.weekStart, 7) })"><span class="arr">›</span></button>
      </div>
      <label v-if="everyone && teams" class="pick">
        <span class="sr-only">{{ t('team.pickTeam') }}</span>
        <select :value="teamId" @change="go({ team: ($event.target as HTMLSelectElement).value })">
          <option value="all">{{ t('team.everyone') }}</option>
          <option v-for="x in teams" :key="x.id" :value="x.id">{{ x.name }}</option>
        </select>
      </label>
      <div class="spacer"></div>
      <button class="btn" type="button" :disabled="!data?.members.length" @click="adding = !adding">{{ t('team.addWork') }}</button>
    </div>

    <p v-if="error" class="error" role="alert">{{ error }} <button class="link" type="button" @click="load">{{ t('common.retry') }}</button></p>
    <p v-else-if="!data" class="muted">{{ t('common.loading') }}</p>

    <template v-if="data">
      <section v-if="adding" class="card add" :aria-label="t('team.assign.title')">
        <p class="ch">{{ t('team.assign.title') }}</p>
        <AssignWork :people="people" :time-zone="zone" @assigned="load" @close="adding = false" />
      </section>

      <div class="stats">
        <div class="card stat">
          <span class="v">{{ data.stats.unassignedThisWeek }}</span><span class="l">{{ t('team.stats.unassigned') }}</span>
          <span class="s">{{ t('team.stats.unassignedSub', { n: data.stats.unassignedLastWeek }) }}</span>
        </div>
        <div v-if="clientShare" class="card stat">
          <span class="v">{{ clientShare.value }}</span><span class="l">{{ t('team.stats.clientEmails') }}</span><span class="s">{{ clientShare.sub }}</span>
        </div>
        <div class="card stat">
          <span class="v">{{ data.stats.movedPastWindow }}</span><span class="l">{{ t('team.stats.moved') }}</span>
          <span class="s">{{ data.stats.movedPastWindow === 0 ? t('team.stats.movedNone') : movedWithoutReason === 0 ? t('team.stats.movedAllReasons') : t('team.moved.noReason') }}</span>
        </div>
        <div class="card stat">
          <span class="v">{{ data.stats.silentSlips }}</span><span class="l">{{ t('team.stats.slips') }}</span><span class="s">{{ t('team.stats.slipsSub') }}</span>
        </div>
      </div>

      <p v-if="unreachable.length" class="banner warn" role="note">{{ t('team.push.unreachable', { names: names(unreachable) }) }}</p>

      <section class="card tablecard" :aria-label="t('team.table.label')">
        <p v-if="data.members.length === 0" class="empty">{{ data.team ? t('team.noMembers') : t('team.noOne') }}</p>
        <table v-else class="tbl">
          <thead>
            <tr>
              <th>{{ t('team.table.person') }}</th>
              <th v-for="d in data.days" :key="d" class="num">{{ dayLabel(d) }}</th>
              <th>
                {{ t('team.table.load') }} ·
                <RouterLink v-if="isAdmin(currentUser)" :to="{ name: 'settings-targets' }" class="tl">{{ t('team.table.targets') }}</RouterLink>
                <template v-else>{{ t('team.table.targets') }}</template>
              </th>
              <th class="num">{{ t('team.table.pastWindow') }}</th>
              <th>{{ t('team.table.connected') }}</th>
              <th>{{ t('team.table.push') }}</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="m in data.members" :key="m.userId">
              <td>
                <RouterLink class="pn" :to="{ name: 'person', params: { userId: m.userId }, query: start ? { start } : {} }">{{ m.name }}</RouterLink>
                <div class="s">{{ [m.jobRole, m.partTime ? t('team.partTime') : null].filter(Boolean).join(' · ') }}</div>
                <div v-if="m.teams" class="s teams">{{ m.teams.length ? m.teams.join(', ') : t('team.noTeam') }}</div>
              </td>
              <td v-for="d in data.days" :key="d">
                <div v-if="!dayOf(m, d) || dayOf(m, d)!.off" class="vb off" role="img" :aria-label="t('team.dayOff', { day: dayLabel(d, 'long') })"></div>
                <div
                  v-else
                  class="vb"
                  :class="{ hot: dayBar(dayOf(m, d)!.percent, m.load.range).hot }"
                  role="img"
                  :aria-label="t('team.dayLoad', { day: dayLabel(d, 'long'), percent: pct(dayOf(m, d)!.percent) })"
                  :title="pct(dayOf(m, d)!.percent)"
                >
                  <span :style="{ blockSize: dayBar(dayOf(m, d)!.percent, m.load.range).height }"></span>
                </div>
              </td>
              <td>
                <div class="ut">
                  <span class="v">{{ pct(m.load.percent) }} <span class="chip" :class="chipOf(m).cls">{{ t(chipOf(m).key, { n: chipOf(m).weeks }) }}</span></span>
                  <div class="ur">
                    <div v-if="barOf(m).band" class="band" :style="barOf(m).band!"></div>
                    <div v-if="barOf(m).pin" class="pin" :style="barOf(m).pin!"></div>
                  </div>
                  <span class="s">{{ rangeLine(m) }}</span>
                </div>
              </td>
              <td class="num"><span v-if="m.pastWindow > 0" class="chip warn">{{ m.pastWindow }}</span><template v-else>0</template></td>
              <td>
                <span class="chips">
                  <template v-if="m.connected.mailbox || m.connected.calendar">
                    <span v-if="m.connected.mailbox" class="chip ok">{{ t('team.mailbox') }}</span>
                    <span v-if="m.connected.calendar" class="chip ok">{{ t('team.calendar') }}</span>
                  </template>
                  <span v-else class="chip">{{ t('team.notConnected') }}</span>
                </span>
              </td>
              <td>
                <span class="chip" :class="pushChip[m.push]" :title="m.push === 'reachable' ? undefined : t(`team.push.${m.push}Hint`)">{{ t(`team.push.${m.push}`) }}</span>
              </td>
            </tr>
          </tbody>
        </table>
      </section>

      <section v-if="data.moved.length" class="card tablecard moved" :aria-label="t('team.moved.title')">
        <p class="ch">{{ t('team.moved.title') }}</p>
        <table class="tbl narrow">
          <thead>
            <tr><th>{{ t('team.moved.task') }}</th><th>{{ t('team.moved.who') }}</th><th>{{ t('team.moved.fromTo') }}</th><th>{{ t('team.moved.reason') }}</th></tr>
          </thead>
          <tbody>
            <tr v-for="(x, i) in data.moved" :key="i">
              <td>{{ shownTitle(x.title, t) }}</td>
              <td>{{ x.person }}</td>
              <td>{{ t('team.moved.span', { from: x.from ? when(x.from) : '–', to: x.to ? when(x.to) : '–' }) }}</td>
              <td :class="{ muted: !x.reason }">{{ x.reason ?? t('team.moved.noReason') }}</td>
            </tr>
          </tbody>
        </table>
      </section>

      <WaitingReplies v-if="teamId" :team-id="teamId" :refresh="refreshed" />

      <p v-if="message" class="s msg" role="status">{{ message }}</p>
      <section v-if="data.unassigned.length" class="missions" :aria-label="t('team.missions.label')">
        <div v-for="m in data.unassigned" :key="m.id" class="card mission">
          <div class="mrow">
            <span class="chip warn">{{ t('team.missions.chip') }}</span>
            <span class="t">{{ m.title }}</span>
            <span class="s">{{ targetLine(m) }} · {{ m.pastHalfWindow ? t('team.missions.halfGone') : t('team.missions.openToClaim') }}</span>
            <div class="spacer"></div>
            <button class="btn sm" :class="{ pri: m.pastHalfWindow }" type="button" :disabled="state(m.id).busy" @click="suggest(m)">{{ t('team.missions.suggest') }}</button>
            <button class="btn sm" type="button" :disabled="state(m.id).busy" @click="suggest(m)">{{ t('team.missions.assignTo') }}</button>
          </div>
          <div v-if="state(m.id).open && state(m.id).suggestion" class="mrow pickrow">
            <span class="s">{{ suggestionLine(state(m.id).suggestion!) }}</span>
            <label>
              <span class="sr-only">{{ t('team.missions.assignTo') }}</span>
              <select v-model="state(m.id).pick">
                <option v-for="c in state(m.id).suggestion!.candidates" :key="c.userId" :value="c.userId">
                  {{ t(c.fits ? 'team.missions.candidate' : 'team.missions.candidateNoRoom', { name: c.name, percent: pct(c.loadPercent) }) }}
                </option>
              </select>
            </label>
            <button class="btn sm pri" type="button" :disabled="!state(m.id).pick || state(m.id).busy" @click="assign(m)">{{ pickLabel(state(m.id)) }}</button>
            <button class="btn sm" type="button" @click="state(m.id).open = false">{{ t('team.missions.cancel') }}</button>
          </div>
        </div>
      </section>
    </template>
  </template>
</template>

<style scoped>
:global([dir='rtl']) .arr { display: inline-block; transform: scaleX(-1); }
.pick select, .pickrow select { block-size: 36px; border: 1px solid var(--line-2); border-radius: var(--radius-sm); padding-inline: 10px; font: inherit; background: var(--surface); max-inline-size: 100%; }
.stats { display: flex; flex-wrap: wrap; gap: 16px; margin-block-end: 16px; }
.stat { flex: 1 1 180px; display: flex; flex-direction: column; gap: 4px; }
.stat .v { font-size: 26px; font-weight: 700; letter-spacing: -0.02em; }
.stat .l { font-size: 13px; color: var(--muted); }
.add { margin-block-end: 16px; }
.tablecard { position: relative; padding: 8px 8px 4px; overflow-x: auto; }
.tablecard .empty { padding: 16px; }
.moved { margin-block-start: 16px; padding: 16px 8px 4px; }
.moved .ch { padding-inline: 8px; }
.tbl { inline-size: 100%; border-collapse: collapse; min-inline-size: 820px; }
.tbl.narrow { min-inline-size: 560px; }
.tbl th { text-align: start; font-size: 12px; font-weight: 600; color: var(--muted); padding: 10px 12px; border-block-end: 1px solid var(--line); white-space: nowrap; }
.tbl td { padding: 12px; border-block-end: 1px solid var(--line-soft); vertical-align: middle; }
.tbl.narrow td { font-size: 13px; padding: 10px 12px; }
.tbl tr:hover td { background: #fafafa; }
.tbl .num { text-align: center; }
.tl { font-weight: 500; }
.pn { font-weight: 600; color: var(--ink); text-decoration: none; }
.pn:hover { color: var(--link); }
.vb { inline-size: 28px; block-size: 40px; border-radius: 4px; background: var(--line-soft); position: relative; overflow: hidden; margin: 0 auto; }
.vb span { position: absolute; inset-inline: 0; inset-block-end: 0; background: var(--muted); }
.vb.hot span { background: var(--risk); }
.vb.off { background: repeating-linear-gradient(135deg, var(--off-a) 0 4px, var(--off-b) 4px 8px); }
.ut { display: flex; flex-direction: column; gap: 4px; min-inline-size: 150px; }
.ut .v { font-weight: 600; display: flex; align-items: center; gap: 6px; }
.ur { position: relative; block-size: 8px; border-radius: 4px; background: var(--line-soft); }
.ur .band { position: absolute; inset-block: 0; background: #bbf7d0; border-radius: 4px; }
.ur .pin { position: absolute; inset-block-start: -3px; inline-size: 3px; block-size: 14px; border-radius: 2px; background: var(--ink); margin-inline-start: -1px; }
.chip.ok { background: #dcfce7; color: #14532d; }
.chip.under { background: #e0e7ff; color: #312e81; }
.msg { margin-block: 16px 0; }
.missions { display: flex; flex-direction: column; gap: 12px; margin-block-start: 16px; }
.mission { display: flex; flex-direction: column; gap: 10px; }
.mrow { display: flex; flex-wrap: wrap; align-items: center; gap: 12px; }
.pickrow { padding-block-start: 10px; border-block-start: 1px solid var(--grid); }
.sr-only { position: absolute; inline-size: 1px; block-size: 1px; overflow: hidden; clip: rect(0 0 0 0); white-space: nowrap; }
@media (max-width: 720px) {
  .stat { flex-basis: 140px; }
  .stat .v { font-size: 22px; }
}
</style>
