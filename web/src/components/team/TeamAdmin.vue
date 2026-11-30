<script setup lang="ts">
import { onMounted, reactive, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { teamApi, type Access, type Person, type Team } from '../../api/team'
import { currentUser } from '../../session'

/**
 * Minimal team admin (admins): teams with their manager and members, people with job role and access. A new person,
 * or one whose password is reset, gets a one-time password shown here once; they set their own when they sign in.
 */
const emit = defineEmits<{ changed: [] }>()
const { t } = useI18n()

const teams = ref<Team[]>([])
const people = ref<Person[]>([])
const message = ref('')
const failed = ref(false)

async function load() {
  ;[teams.value, people.value] = await Promise.all([teamApi.teams(), teamApi.people()])
}
onMounted(load)

async function run(action: () => Promise<unknown>, done = t('targets.admin.saved')) {
  failed.value = false
  try {
    await action()
    message.value = done
    await load()
    emit('changed')
  } catch {
    failed.value = true
    message.value = t('targets.admin.failed')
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
  if (window.confirm(t('targets.admin.confirmDelete', { name: team.name }))) void run(() => teamApi.deleteTeam(team.id))
}

const membersOpen = ref<string | null>(null)
const picked = ref<string[]>([])
function openMembers(team: Team) {
  membersOpen.value = membersOpen.value === team.id ? null : team.id
  picked.value = team.members.map((m) => m.id)
}
const saveMembers = (team: Team) => run(async () => {
  await teamApi.setMembers(team.id, picked.value)
  membersOpen.value = null
})

// People
const levels: Access[] = ['member', 'manager', 'admin']
const setJobRole = (p: Person, jobRole: string) => (jobRole.trim() || null) !== p.jobRole && run(() => teamApi.updatePerson(p.id, { jobRole: jobRole.trim() || null }))
const setAccess = (p: Person, access: Access) => run(() => teamApi.updatePerson(p.id, { jobRole: p.jobRole, access }))

const newPerson = reactive({ displayName: '', email: '', jobRole: '', access: 'member' as Access })
async function addPerson() {
  failed.value = false
  try {
    const created = await teamApi.addPerson({ ...newPerson, jobRole: newPerson.jobRole || null })
    message.value = t('targets.admin.added', { name: created.person.name, password: created.temporaryPassword })
    newPerson.displayName = newPerson.email = newPerson.jobRole = ''
    await load()
    emit('changed')
  } catch {
    failed.value = true
    message.value = t('targets.admin.failed')
  }
}

// Not your own: you change yours from the profile menu.
async function resetPassword(p: Person) {
  if (!window.confirm(t('targets.admin.confirmReset', { name: p.name }))) return
  failed.value = false
  try {
    const { temporaryPassword } = await teamApi.resetPassword(p.id)
    message.value = t('targets.admin.reset', { name: p.name, password: temporaryPassword })
  } catch {
    failed.value = true
    message.value = t('targets.admin.failed')
  }
}
</script>

<template>
  <section class="card admin" :aria-label="t('targets.admin.title')">
    <div class="head">
      <h2>{{ t('targets.admin.title') }}</h2>
      <span class="s">{{ t('targets.admin.hint') }}</span>
    </div>
    <p v-if="message" :class="failed ? 'error' : 's'" role="status">{{ message }}</p>

    <p class="ch">{{ t('targets.admin.teams') }}</p>
    <div class="list">
      <div v-for="team in teams" :key="team.id" class="team">
        <div class="trow">
          <label class="field name">
            <span class="sr-only">{{ t('targets.admin.teamName') }}</span>
            <input :value="team.name" maxlength="200" @change="rename(team, ($event.target as HTMLInputElement).value)" />
          </label>
          <label class="field">
            <span class="sr-only">{{ t('targets.admin.manager') }}</span>
            <select :value="team.managerId ?? ''" @change="setManager(team, ($event.target as HTMLSelectElement).value)">
              <option value="">{{ t('targets.admin.noManager') }}</option>
              <option v-for="p in people" :key="p.id" :value="p.id">{{ p.name }}</option>
            </select>
          </label>
          <button class="btn sm" type="button" :aria-expanded="membersOpen === team.id" @click="openMembers(team)">{{ t('targets.admin.editMembers') }}</button>
          <button class="btn sm" type="button" @click="removeTeam(team)">{{ t('targets.admin.delete') }}</button>
        </div>
        <div class="chips">
          <span v-for="m in team.members" :key="m.id" class="tg">{{ m.name }}</span>
        </div>
        <form v-if="membersOpen === team.id" class="members" @submit.prevent="saveMembers(team)">
          <fieldset class="field">
            <legend>{{ t('targets.admin.members') }}</legend>
            <label v-for="p in people" :key="p.id" class="check"><input v-model="picked" type="checkbox" :value="p.id" /> {{ p.name }}</label>
          </fieldset>
          <button class="btn sm pri" type="submit">{{ t('targets.save') }}</button>
        </form>
      </div>
      <form class="trow" @submit.prevent="createTeam">
        <label class="field name">
          <span class="sr-only">{{ t('targets.admin.teamName') }}</span>
          <input v-model="newTeam.name" maxlength="200" required :placeholder="t('targets.admin.newTeam')" />
        </label>
        <label class="field">
          <span class="sr-only">{{ t('targets.admin.manager') }}</span>
          <select v-model="newTeam.managerId">
            <option value="">{{ t('targets.admin.noManager') }}</option>
            <option v-for="p in people" :key="p.id" :value="p.id">{{ p.name }}</option>
          </select>
        </label>
        <button class="btn sm pri" type="submit">{{ t('targets.admin.create') }}</button>
      </form>
    </div>

    <p class="ch">{{ t('targets.admin.people') }}</p>
    <div class="scroll">
      <table class="tbl">
        <thead><tr><th>{{ t('targets.admin.name') }}</th><th>{{ t('targets.admin.jobRole') }}</th><th>{{ t('targets.admin.access') }}</th><th><span class="sr-only">{{ t('targets.admin.resetPassword') }}</span></th></tr></thead>
        <tbody>
          <tr v-for="p in people" :key="p.id">
            <td><b>{{ p.name }}</b><div class="s">{{ p.email }}</div></td>
            <td>
              <input class="inp" :value="p.jobRole ?? ''" maxlength="100" :aria-label="t('targets.admin.jobRole')" :placeholder="t('targets.admin.jobRolePlaceholder')" @change="setJobRole(p, ($event.target as HTMLInputElement).value)" />
            </td>
            <td>
              <select class="inp" :value="p.access" :aria-label="t('targets.admin.access')" :disabled="p.id === currentUser?.id" @change="setAccess(p, ($event.target as HTMLSelectElement).value as Access)">
                <option v-for="l in levels" :key="l" :value="l">{{ t(`targets.admin.accessLevel.${l}`) }}</option>
              </select>
            </td>
            <td>
              <button v-if="p.id !== currentUser?.id" class="btn sm" type="button" @click="resetPassword(p)">{{ t('targets.admin.resetPassword') }}</button>
            </td>
          </tr>
        </tbody>
      </table>
    </div>

    <form class="trow add" @submit.prevent="addPerson">
      <label class="field">{{ t('targets.admin.name') }}<input v-model="newPerson.displayName" maxlength="200" required /></label>
      <label class="field">{{ t('targets.admin.email') }}<input v-model="newPerson.email" type="email" maxlength="256" required /></label>
      <label class="field">{{ t('targets.admin.jobRole') }}<input v-model="newPerson.jobRole" maxlength="100" :placeholder="t('targets.admin.jobRolePlaceholder')" /></label>
      <label class="field">
        {{ t('targets.admin.access') }}
        <select v-model="newPerson.access">
          <option v-for="l in levels" :key="l" :value="l">{{ t(`targets.admin.accessLevel.${l}`) }}</option>
        </select>
      </label>
      <button class="btn pri" type="submit">{{ t('targets.admin.addPerson') }}</button>
    </form>
  </section>
</template>

<style scoped>
.admin { display: flex; flex-direction: column; gap: 12px; padding: 20px; }
.head { display: flex; flex-wrap: wrap; gap: 12px; align-items: baseline; }
.head h2 { margin: 0; font-size: 18px; }
.ch { margin: 8px 0 0; }
.list { display: flex; flex-direction: column; gap: 10px; }
.team { display: flex; flex-direction: column; gap: 8px; padding-block-end: 10px; border-block-end: 1px solid var(--line-soft); }
.trow { display: flex; flex-wrap: wrap; gap: 8px; align-items: flex-end; }
.trow .field { flex: 1 1 160px; }
.trow .field.name { flex: 2 1 200px; }
.field input:where(:not([type=checkbox])), .field select, .inp { block-size: 36px; border: 1px solid var(--line-2); border-radius: var(--radius-sm); padding-inline: 10px; font: inherit; font-size: 14px; background: var(--surface); box-sizing: border-box; inline-size: 100%; }
.members { display: flex; flex-direction: column; gap: 8px; }
.members fieldset { display: flex; flex-flow: row wrap; gap: 6px 16px; }
.check { display: inline-flex; align-items: center; gap: 6px; font-weight: 400; }
.scroll { position: relative; overflow-x: auto; }
.tbl { inline-size: 100%; border-collapse: collapse; min-inline-size: 560px; }
.tbl th { text-align: start; font-size: 12px; font-weight: 600; color: var(--muted); padding: 8px 10px; border-block-end: 1px solid var(--line); }
.tbl td { padding: 8px 10px; border-block-end: 1px solid var(--line-soft); vertical-align: middle; }
.add { margin-block-start: 4px; }
.sr-only { position: absolute; inline-size: 1px; block-size: 1px; overflow: hidden; clip: rect(0 0 0 0); white-space: nowrap; }
</style>
