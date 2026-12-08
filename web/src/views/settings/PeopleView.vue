<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiError } from '../../api/http'
import { teamApi, type Access, type Invite, type Person, type Team } from '../../api/team'
import { countryName, holidaysApi } from '../../api/holidays'
import { ago } from '../../lib/connections'
import { currentUser } from '../../session'
import { useLive } from '../../lib/live'
import { gapMinutes, gapSize } from '../../lib/zones'

/**
 * People and teams (Admin; the designs' Users tab). Invite someone: Kept emails them a single-use link to choose a
 * password (or the admin gets the link to pass on, when this install can't send email). Each person's teams, job role
 * (role ranges match it), where they work from, their time zone (an invite gets the org's), access, and whether they
 * have signed in yet, with "Resend invite" until they do. Then the
 * teams: name, manager, members. Ranges stay in Capacity targets.
 */
const { t, locale } = useI18n()

const teams = ref<Team[]>([])
/** Countries with a public holiday list, for where each person works from. */
const countries = ref<{ code: string; name: string }[]>([])
const countryOptions = computed(() =>
  countries.value.map((c) => ({ code: c.code, name: countryName(c.code, locale.value) })).sort((a, b) => a.name.localeCompare(b.name, locale.value)))
const people = ref<Person[]>([])
const loadFailed = ref(false)
const notice = ref<{ text: string; bad?: boolean } | null>(null)

async function load() {
  try {
    ;[teams.value, people.value] = await Promise.all([teamApi.teams(), teamApi.people()])
    if (!countries.value.length) countries.value = await holidaysApi.countries().catch(() => [])
    loadFailed.value = false
  } catch {
    loadFailed.value = true
  }
}
onMounted(load)
useLive(['team'], load)

async function run(action: () => Promise<unknown>, done = t('people.saved')) {
  try {
    await action()
    notice.value = { text: done }
    await load()
  } catch {
    notice.value = { text: t('people.failed'), bad: true }
  }
}

// Invite
const levels: Access[] = ['member', 'manager', 'admin']
const draft = reactive({ displayName: '', email: '', jobRole: '', access: 'member' as Access })
const inviting = ref(false)
const inviteError = ref('')
/** The last invite sent from here, with whom it was for: the result banner and its link. */
const sent = ref<{ name: string; email: string; invite: Invite; again: boolean } | null>(null)
const copied = ref(false)

async function invite() {
  inviting.value = true
  inviteError.value = ''
  try {
    const created = await teamApi.addPerson({ ...draft, displayName: draft.displayName.trim(), email: draft.email.trim(), jobRole: draft.jobRole.trim() || null })
    sent.value = { name: created.person.name, email: created.person.email, invite: created.invite, again: false }
    copied.value = false
    notice.value = null
    draft.displayName = draft.email = draft.jobRole = ''
    draft.access = 'member'
    await load()
  } catch (e) {
    inviteError.value = e instanceof ApiError && e.fieldErrors.email?.some((m) => m.includes('already')) ? t('people.invite.taken') : t('people.invite.error')
  } finally {
    inviting.value = false
  }
}

async function resend(p: Person) {
  try {
    sent.value = { name: p.name, email: p.email, invite: await teamApi.invite(p.id), again: true }
    copied.value = false
    notice.value = null
  } catch {
    notice.value = { text: t('people.failed'), bad: true }
  }
}

async function copyLink() {
  if (!sent.value) return
  await navigator.clipboard?.writeText(sent.value.invite.link).catch(() => undefined)
  copied.value = true
}

const sentText = computed(() => {
  const s = sent.value
  if (!s) return ''
  if (s.invite.emailed) return t(s.again ? 'people.invite.resent' : 'people.invite.sent', { email: s.email })
  return t(s.invite.problem === 'failed' ? 'people.invite.failed' : 'people.invite.notConfigured', { name: s.name })
})

// People
const teamName = (id: string) => teams.value.find((x) => x.id === id)?.name ?? ''
const invitedCount = computed(() => people.value.filter((p) => !p.lastActiveAt).length)
const sorted = computed(() => [...people.value].sort((a, b) => Number(!!a.lastActiveAt) - Number(!!b.lastActiveAt) || a.name.localeCompare(b.name, locale.value)))
const seen = (p: Person) => (p.lastActiveAt ? t('people.list.seen', { when: ago(p.lastActiveAt, new Date(), locale.value) }) : t('people.list.notSignedIn'))

const setJobRole = (p: Person, jobRole: string) => (jobRole.trim() || null) !== p.jobRole && run(() => teamApi.updatePerson(p.id, { jobRole: jobRole.trim() || null }))
const setCountry = (p: Person, country: string) => run(() => holidaysApi.setCountry(p.id, country || null))
const timeZones = Intl.supportedValuesOf('timeZone')
const zonesFor = (p: Person) => (p.timeZone && !timeZones.includes(p.timeZone) ? [p.timeZone, ...timeZones] : timeZones)
const setTimeZone = (p: Person, zone: string) => run(() => teamApi.setTimeZone(p.id, zone))
/** How their clock stands to yours: a wrong zone shows at a glance ("Same time as you" for someone in Manila). */
function zoneHint(p: Person) {
  const mine = currentUser.value?.timeZone
  if (!p.timeZone || !mine || p.id === currentUser.value?.id) return ''
  const gap = gapMinutes(p.timeZone, mine)
  return gap === 0 ? t('people.list.zoneSame') : t(gap < 0 ? 'people.list.zoneBehind' : 'people.list.zoneAhead', { gap: gapSize(gap, locale.value) })
}
/** The empty choice: their time zone's country by name, or "Not set" when the time zone doesn't say. */
const zoneCountry = (p: Person) =>
  !p.country && p.countryInUse ? countryName(p.countryInUse, locale.value) : p.country ? t('people.list.countryFromZoneShort') : t('people.list.countryUnknown')
const setAccess = (p: Person, access: Access) => run(() => teamApi.updatePerson(p.id, { jobRole: p.jobRole, access }))

// Not your own: you change yours from the profile menu.
async function resetPassword(p: Person) {
  if (!window.confirm(t('people.list.confirmReset', { name: p.name }))) return
  try {
    const { temporaryPassword } = await teamApi.resetPassword(p.id)
    notice.value = { text: t('people.list.reset', { name: p.name, password: temporaryPassword }) }
  } catch {
    notice.value = { text: t('people.failed'), bad: true }
  }
}

// Teams
const newTeam = reactive({ name: '', managerId: '' })
const createTeam = () =>
  run(async () => {
    await teamApi.createTeam(newTeam.name.trim(), newTeam.managerId || null)
    newTeam.name = ''
    newTeam.managerId = ''
  })
const setManager = (team: Team, managerId: string) => run(() => teamApi.updateTeam(team.id, team.name, managerId || null))
const rename = (team: Team, name: string) => name.trim() && name.trim() !== team.name && run(() => teamApi.updateTeam(team.id, name.trim(), team.managerId))
function removeTeam(team: Team) {
  if (window.confirm(t('people.teams.confirmDelete', { name: team.name }))) void run(() => teamApi.deleteTeam(team.id))
}

const membersOpen = ref<string | null>(null)
const picked = ref<string[]>([])
function openMembers(team: Team) {
  membersOpen.value = membersOpen.value === team.id ? null : team.id
  picked.value = team.members.map((m) => m.id)
}
const saveMembers = (team: Team) =>
  run(async () => {
    await teamApi.setMembers(team.id, picked.value)
    membersOpen.value = null
  })
</script>

<template>
  <div class="page-people">
    <p class="muted lead">{{ t('people.lead') }}</p>
    <p v-if="loadFailed" class="banner bad" role="alert">{{ t('people.loadFailed') }}</p>
    <p v-if="notice" class="banner" :class="{ bad: notice.bad }" role="status">{{ notice.text }}</p>

    <section class="card block" :aria-labelledby="'invite-h'">
      <div class="head">
        <h2 id="invite-h">{{ t('people.invite.title') }}</h2>
        <span class="s">{{ t('people.invite.hint') }}</span>
      </div>
      <form class="invite" @submit.prevent="invite">
        <label class="field">{{ t('people.invite.name') }}<input v-model="draft.displayName" maxlength="200" required autocomplete="off" /></label>
        <label class="field wide">{{ t('people.invite.email') }}<input v-model="draft.email" type="email" maxlength="256" required autocomplete="off" dir="ltr" /></label>
        <label class="field">{{ t('people.list.jobRole') }}<input v-model="draft.jobRole" maxlength="100" :placeholder="t('people.list.jobRolePlaceholder')" /></label>
        <label class="field narrow">
          {{ t('people.list.access') }}
          <select v-model="draft.access">
            <option v-for="l in levels" :key="l" :value="l">{{ t(`people.access.${l}`) }}</option>
          </select>
        </label>
        <button class="btn pri lg" type="submit" :disabled="inviting">{{ inviting ? t('people.invite.sending') : t('people.invite.send') }}</button>
      </form>
      <p v-if="inviteError" class="error" role="alert">{{ inviteError }}</p>
      <div v-if="sent" class="sent banner" :class="sent.invite.emailed ? '' : sent.invite.problem === 'failed' ? 'bad' : 'warn'" role="status">
        <span>{{ sentText }}</span>
        <div v-if="!sent.invite.emailed" class="linkrow">
          <label class="sr-only" for="invite-link">{{ t('people.invite.link') }}</label>
          <input id="invite-link" class="link" :value="sent.invite.link" readonly dir="ltr" @focus="($event.target as HTMLInputElement).select()" />
          <button class="btn sm" type="button" @click="copyLink">{{ copied ? t('people.invite.copied') : t('people.invite.copy') }}</button>
        </div>
        <span v-if="sent.invite.problem === 'not-configured'" class="s fix">{{ t('people.invite.notConfiguredFix') }}</span>
      </div>
    </section>

    <section class="card block" :aria-labelledby="'people-h'">
      <div class="head">
        <h2 id="people-h">{{ t('people.list.title') }}</h2>
        <span class="s">{{ t('people.list.count', { n: people.length }) }}<template v-if="invitedCount"> · {{ t('people.list.invitedCount', { n: invitedCount }) }}</template></span>
      </div>
      <div class="scroll">
        <table class="tbl">
          <thead>
            <tr>
              <th>{{ t('people.list.person') }}</th>
              <th>{{ t('people.list.status') }}</th>
              <th>{{ t('people.list.teams') }}</th>
              <th>{{ t('people.list.jobRole') }}</th>
              <th>{{ t('people.list.country') }}</th>
              <th>{{ t('people.list.timeZone') }}</th>
              <th>{{ t('people.list.access') }}</th>
              <th><span class="sr-only">{{ t('people.list.resend') }}</span></th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="p in sorted" :key="p.id" :class="{ invited: !p.lastActiveAt }">
              <td class="who">
                <b>{{ p.name }}</b><span v-if="p.id === currentUser?.id" class="s"> ({{ t('people.list.you') }})</span>
                <div class="s" dir="ltr">{{ p.email }}</div>
              </td>
              <td class="status" :data-label="t('people.list.status')">
                <span class="chip" :class="p.lastActiveAt ? 'ok' : 'warn'">{{ p.lastActiveAt ? t('people.list.active') : t('people.list.invited') }}</span>
                <div class="s">{{ seen(p) }}</div>
              </td>
              <td class="teams" :data-label="t('people.list.teams')">
                <span v-for="id in p.teamIds" :key="id" class="tg">{{ teamName(id) }}</span>
                <span v-if="!p.teamIds.length" class="s">{{ t('people.list.noTeam') }}</span>
              </td>
              <td class="role" :data-label="t('people.list.jobRole')">
                <input class="inp" :value="p.jobRole ?? ''" maxlength="100" :aria-label="t('people.list.jobRole')" :placeholder="t('people.list.jobRolePlaceholder')" @change="setJobRole(p, ($event.target as HTMLInputElement).value)" />
              </td>
              <td class="country" :data-label="t('people.list.country')">
                <select class="inp" :class="{ unset: !p.countryInUse }" :value="p.country ?? ''" :aria-label="t('people.list.country')" @change="setCountry(p, ($event.target as HTMLSelectElement).value)">
                  <option value="">{{ zoneCountry(p) }}</option>
                  <option v-for="c in countryOptions" :key="c.code" :value="c.code">{{ c.name }}</option>
                </select>
                <div v-if="!p.country" class="s hint" :class="{ warn: !p.countryInUse }">{{ p.countryInUse ? t('people.list.countryFromZone') : t('people.list.countryNoHolidays') }}</div>
              </td>
              <td class="zone" :data-label="t('people.list.timeZone')">
                <select class="inp" :value="p.timeZone ?? ''" :aria-label="t('people.list.timeZone')" dir="ltr" @change="setTimeZone(p, ($event.target as HTMLSelectElement).value)">
                  <option v-for="z in zonesFor(p)" :key="z" :value="z">{{ z }}</option>
                </select>
                <div v-if="zoneHint(p)" class="s hint">{{ zoneHint(p) }}</div>
              </td>
              <td class="access" :data-label="t('people.list.access')">
                <select class="inp" :value="p.access" :aria-label="t('people.list.access')" :disabled="p.id === currentUser?.id" @change="setAccess(p, ($event.target as HTMLSelectElement).value as Access)">
                  <option v-for="l in levels" :key="l" :value="l">{{ t(`people.access.${l}`) }}</option>
                </select>
              </td>
              <td v-if="!p.lastActiveAt || p.id !== currentUser?.id" class="acts">
                <button v-if="!p.lastActiveAt" class="btn sm soft" type="button" @click="resend(p)">{{ t('people.list.resend') }}</button>
                <button v-else-if="p.id !== currentUser?.id" class="btn sm" type="button" @click="resetPassword(p)">{{ t('people.list.resetPassword') }}</button>
              </td>
            </tr>
          </tbody>
        </table>
      </div>
      <p class="s">{{ t('people.list.accessHelp') }}</p>
    </section>

    <section class="card block" :aria-labelledby="'teams-h'">
      <div class="head">
        <h2 id="teams-h">{{ t('people.teams.title') }}</h2>
        <span class="s">{{ t('people.teams.hint') }}</span>
      </div>
      <p v-if="!teams.length" class="s">{{ t('people.teams.none') }}</p>
      <div v-for="team in teams" :key="team.id" class="team">
        <div class="trow">
          <label class="field name">
            <span class="lbl">{{ t('people.teams.name') }}</span>
            <input :value="team.name" maxlength="200" class="tname" @change="rename(team, ($event.target as HTMLInputElement).value)" />
          </label>
          <label class="field mgr">
            <span class="lbl">{{ t('people.teams.manager') }}</span>
            <select :value="team.managerId ?? ''" @change="setManager(team, ($event.target as HTMLSelectElement).value)">
              <option value="">{{ t('people.teams.noManager') }}</option>
              <option v-for="p in people" :key="p.id" :value="p.id">{{ p.name }}</option>
            </select>
          </label>
          <div class="tacts">
            <button class="btn sm" type="button" :aria-expanded="membersOpen === team.id" @click="openMembers(team)">{{ t('people.teams.editMembers') }}</button>
            <button class="btn sm danger" type="button" @click="removeTeam(team)">{{ t('people.teams.delete') }}</button>
          </div>
        </div>
        <div class="chips">
          <span class="s">{{ t('people.teams.memberCount', team.members.length) }}</span>
          <span v-for="m in team.members" :key="m.id" class="tg">{{ m.name }}</span>
        </div>
        <form v-if="membersOpen === team.id" class="members" @submit.prevent="saveMembers(team)">
          <fieldset class="field">
            <legend>{{ t('people.teams.members') }}</legend>
            <label v-for="p in people" :key="p.id" class="check"><input v-model="picked" type="checkbox" :value="p.id" /> {{ p.name }}</label>
          </fieldset>
          <div><button class="btn sm pri" type="submit">{{ t('settings.save') }}</button></div>
        </form>
      </div>
      <form class="trow new" @submit.prevent="createTeam">
        <label class="field name">
          {{ t('people.teams.new') }}
          <input v-model="newTeam.name" maxlength="200" required :placeholder="t('people.teams.name')" />
        </label>
        <label class="field mgr">
          {{ t('people.teams.manager') }}
          <select v-model="newTeam.managerId">
            <option value="">{{ t('people.teams.noManager') }}</option>
            <option v-for="p in people" :key="p.id" :value="p.id">{{ p.name }}</option>
          </select>
        </label>
        <button class="btn pri" type="submit">{{ t('people.teams.create') }}</button>
      </form>
    </section>
  </div>
</template>

<style scoped>
.page-people { display: flex; flex-direction: column; gap: 16px; max-inline-size: 1040px; }
.lead { margin: 0; }
.page-people > .banner { margin: 0; }
.block { display: flex; flex-direction: column; gap: 14px; padding: 20px; }
.head { display: flex; flex-wrap: wrap; gap: 4px 12px; align-items: baseline; }
.head h2 { margin: 0; font-size: 18px; }
.invite { display: flex; flex-wrap: wrap; gap: 12px; align-items: flex-end; }
.invite .field { flex: 1 1 160px; }
.invite .field.wide { flex: 1.4 1 220px; }
.invite .field.narrow { flex: 0 1 140px; }
.invite input, .invite select { inline-size: 100%; }
.sent { display: flex; flex-direction: column; gap: 8px; margin: 0; }
.linkrow { display: flex; gap: 8px; align-items: center; }
.link { flex: 1; min-inline-size: 0; block-size: 32px; border: 1px solid var(--line-2); border-radius: var(--radius-sm); padding-inline: 10px; font: inherit; font-size: 13px; background: var(--surface); color: var(--ink); }
.fix { color: inherit; opacity: 0.85; }
.scroll { position: relative; overflow-x: auto; margin-inline: -8px; }
.tbl { inline-size: 100%; border-collapse: collapse; min-inline-size: 960px; }
.tbl th { text-align: start; font-size: 12px; font-weight: 600; color: var(--muted); padding: 8px; border-block-end: 1px solid var(--line); white-space: nowrap; }
.tbl td { padding: 10px 8px; border-block-end: 1px solid var(--line-soft); vertical-align: middle; }
.tbl tr:last-child td { border-block-end: 0; }
.tbl td .tg { margin-inline-end: 4px; }
.who { min-inline-size: 180px; }
.status { white-space: nowrap; }
.status .s { margin-block-start: 3px; }
.acts { text-align: end; white-space: nowrap; }
.inp.unset { color: var(--warn-ink, var(--muted)); }
.country .hint, .zone .hint { margin-block-start: 3px; }
.country .hint.warn { color: var(--warn-ink, var(--muted)); }
.inp { block-size: 34px; border: 1px solid var(--line-2); border-radius: var(--radius-sm); padding-inline: 8px; font: inherit; font-size: 13px; background: var(--surface); box-sizing: border-box; inline-size: 100%; min-inline-size: 120px; }
.team { display: flex; flex-direction: column; gap: 8px; padding-block: 12px; border-block-start: 1px solid var(--line-soft); }
.trow { display: flex; flex-wrap: wrap; gap: 10px; align-items: flex-end; }
.trow .field.name { flex: 2 1 200px; }
.trow .field.mgr { flex: 1 1 180px; }
.trow .field input, .trow .field select { inline-size: 100%; }
.lbl { font-size: 12px; color: var(--muted); font-weight: 500; }
.tname { font-weight: 600; }
.tacts { display: flex; gap: 8px; }
.chips { display: flex; flex-wrap: wrap; gap: 4px; align-items: center; }
.chips .s { margin-inline-end: 6px; }
.members { display: flex; flex-direction: column; gap: 10px; padding: 12px; border-radius: var(--radius-sm); background: var(--bg); }
.members fieldset { display: flex; flex-flow: row wrap; gap: 6px 16px; }
.check { display: inline-flex; align-items: center; gap: 6px; font-weight: 400; }
.new { padding-block-start: 14px; border-block-start: 1px solid var(--line-soft); }
/* A phone: each person is a small card, fields under each other, instead of a table to scroll sideways. */
@media (max-width: 720px) {
  .scroll { overflow: visible; margin-inline: 0; }
  .tbl { min-inline-size: 0; }
  .tbl thead { display: none; }
  .tbl, .tbl tbody, .tbl tr, .tbl td { display: block; }
  .tbl tr { display: grid; grid-template-columns: 1fr 1fr; gap: 10px 12px; padding-block: 14px; border-block-end: 1px solid var(--line-soft); }
  .tbl tr:last-child { border-block-end: 0; }
  .tbl td { padding: 0; border: 0; }
  .tbl td.who { grid-column: 1 / -1; min-inline-size: 0; }
  .tbl td.status, .tbl td.teams, .tbl td.acts { grid-column: 1 / -1; }
  .tbl td.status { display: flex; align-items: center; gap: 8px; }
  .tbl td.status .s { margin: 0; }
  .tbl td.country, .tbl td.zone { grid-column: 1 / -1; }
  .tbl td.role::before, .tbl td.access::before, .tbl td.country::before, .tbl td.zone::before { content: attr(data-label); display: block; font-size: 12px; color: var(--muted); margin-block-end: 4px; }
  .tbl td.acts { text-align: start; }
  .inp { min-inline-size: 0; }
}
.sr-only { position: absolute; inline-size: 1px; block-size: 1px; overflow: hidden; clip: rect(0 0 0 0); white-space: nowrap; }
</style>
