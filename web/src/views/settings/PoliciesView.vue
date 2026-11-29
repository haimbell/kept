<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { ApiError } from '../../api/http'
import {
  assignmentStrategies, escalationAudiences, newPolicy, policiesApi, policyClocks, triggerSources,
  type ClientTiers, type Policy, type PolicyFields, type PolicyOptions,
} from '../../api/policies'
import { isAdmin } from '../../api/auth'
import { templatesApi, type PolicyTemplate } from '../../api/templates'
import PolicyTemplateGallery from '../../components/templates/PolicyTemplateGallery.vue'
import { parseEffort } from '../../lib/duration'
import { formatMinutes } from '../../lib/time'
import { currentUser } from '../../session'

/**
 * Response policies (design: Policies): how fast a kind of outside event must be answered, who owns it and how it
 * escalates; and the client tiers they key on (domain and email rules here, a CRM field can override).
 * Templates come first: Add from the gallery, or start from blank.
 */
const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()

const policies = ref<Policy[]>([])
const options = ref<PolicyOptions | null>(null)
const tiers = ref<ClientTiers | null>(null)
const selectedId = ref<string | null>(null)
const draft = ref<PolicyFields>(newPolicy())
const target = ref('')
const deadline = ref('')
const effort = ref('')
const senders = ref('')
const errors = ref<Record<string, string[]>>({})
const message = ref<{ text: string; bad: boolean } | null>(null)
const secret = ref<string | null>(null)
const busy = ref(false)
const templates = ref<PolicyTemplate[]>([])
const adding = ref<string | null>(null)
/** The editor shows a policy, or a new one someone chose to start from blank; never a bare form on its own. */
const creating = ref(false)
const admin = computed(() => isAdmin(currentUser.value))

const selected = computed(() => policies.value.find((p) => p.id === selectedId.value) ?? null)
const isNew = computed(() => selectedId.value === null)
const showEditor = computed(() => selectedId.value !== null || creating.value)
/** Client tiers, sender filters and the wording check are about email. */
const isMail = computed(() => draft.value.source === 'mailbox' || draft.value.source === 'sharedInbox')

/** "1 h 30 min", a form parseEffort reads back in any UI language. */
const durationText = (minutes: number) => {
  const h = Math.floor(minutes / 60)
  const m = minutes % 60
  return [h ? `${h} h` : '', m ? `${m} min` : ''].filter(Boolean).join(' ') || '0 min'
}
const fmt = (m: number) => formatMinutes(m, locale.value)

/** The editable part of a policy, copied so edits don't touch the list until saved. */
function toFields(p: PolicyFields): PolicyFields {
  return {
    name: p.name, status: p.status, source: p.source, clientTier: p.clientTier, checkWording: p.checkWording, senderFilters: [...p.senderFilters],
    sharedInboxConnectionId: p.sharedInboxConnectionId, assignment: p.assignment, namedUserId: p.namedUserId, eligibleRole: p.eligibleRole,
    eligibleUserIds: [...p.eligibleUserIds], backupUserId: p.backupUserId, targetMinutes: p.targetMinutes, deadlineMinutes: p.deadlineMinutes, clock: p.clock,
    taskEffortSeconds: p.taskEffortSeconds, taskMinBlockMinutes: p.taskMinBlockMinutes, taskContextId: p.taskContextId, escalation: p.escalation.map((x) => ({ ...x })),
  }
}

function edit(policy: Policy | null) {
  selectedId.value = policy?.id ?? null
  creating.value = policy === null
  const fields = toFields(policy ?? newPolicy())
  draft.value = fields
  target.value = durationText(fields.targetMinutes)
  deadline.value = durationText(fields.deadlineMinutes)
  effort.value = fields.taskEffortSeconds ? durationText(Math.round(fields.taskEffortSeconds / 60)) : ''
  senders.value = fields.senderFilters.join(', ')
  errors.value = {}
  secret.value = null
}

async function load() {
  const [p, o, tr, tp] = await Promise.all([policiesApi.list(), policiesApi.options(), policiesApi.tiers(), templatesApi.list(locale.value)])
  policies.value = p
  options.value = o
  tiers.value = tr
  templates.value = tp.policies
}
onMounted(async () => {
  await load().catch(() => (message.value = { text: t('policies.loadFailed'), bad: true }))
  const wanted = typeof route.query.id === 'string' ? policies.value.find((p) => p.id === route.query.id) : null
  const first = wanted ?? policies.value[0]
  if (first) edit(first)
})
watch(selectedId, (id) => void router.replace({ query: id ? { id } : {} }))

const summary = (p: Policy) =>
  [t('policies.summaryTarget', { d: fmt(p.targetMinutes) }), t('policies.summaryDeadline', { d: fmt(p.deadlineMinutes) }), t(`policies.assignments.${p.assignment}`)].join(' · ')
const stats = computed(() => {
  const s = selected.value?.stats
  if (!s) return null
  return s.withinDeadlinePercent === null ? t('policies.statsNone', { n: s.triggers }) : t('policies.stats', { n: s.triggers, pct: s.withinDeadlinePercent })
})

function fields(): PolicyFields | null {
  const e: Record<string, string[]> = {}
  const targetSeconds = parseEffort(target.value)
  const deadlineSeconds = parseEffort(deadline.value)
  const effortSeconds = effort.value.trim() ? parseEffort(effort.value) : null
  if (targetSeconds === null) e.targetMinutes = [t('policies.durationUnclear')]
  if (deadlineSeconds === null) e.deadlineMinutes = [t('policies.durationUnclear')]
  if (effort.value.trim() && effortSeconds === null) e.taskEffortSeconds = [t('policies.durationUnclear')]
  errors.value = e
  if (Object.keys(e).length) return null
  return {
    ...draft.value,
    targetMinutes: Math.round(targetSeconds! / 60),
    deadlineMinutes: Math.round(deadlineSeconds! / 60),
    taskEffortSeconds: effortSeconds,
    senderFilters: senders.value.split(/[,\s]+/).map((x) => x.trim()).filter(Boolean),
    clientTier: draft.value.clientTier || null,
  }
}

async function save(status?: Policy['status']) {
  const f = fields()
  if (!f) return
  if (status) f.status = status
  busy.value = true
  message.value = null
  try {
    const result = isNew.value ? await policiesApi.create(f) : await policiesApi.update(selectedId.value!, f)
    await load()
    edit(policies.value.find((p) => p.id === result.policy.id) ?? null)
    secret.value = result.webhookSecret
    message.value = { text: t('policies.saved'), bad: false }
  } catch (e) {
    if (e instanceof ApiError && e.status === 400) errors.value = e.fieldErrors
    else message.value = { text: t('policies.saveFailed'), bad: true }
  } finally {
    busy.value = false
  }
}
async function rotate() {
  if (!selected.value || !window.confirm(t('policies.confirmRotate'))) return
  const result = await policiesApi.rotateSecret(selected.value.id)
  secret.value = result.webhookSecret
}
async function remove() {
  if (!selected.value || !window.confirm(t('policies.confirmDelete', { name: selected.value.name }))) return
  await policiesApi.remove(selected.value.id)
  await load()
  const next = policies.value[0]
  if (next) edit(next)
  else {
    selectedId.value = null
    creating.value = false
  }
}
async function addTemplate(key: string) {
  adding.value = key
  message.value = null
  try {
    const policy = await templatesApi.addPolicy(key, locale.value)
    await load()
    edit(policies.value.find((p) => p.id === policy.id) ?? null)
    // A webhook needs its secret to work; it is shown once, now.
    if (policy.source === 'webhook' && !policy.hasWebhookSecret) {
      secret.value = (await policiesApi.rotateSecret(policy.id)).webhookSecret
      await load()
    }
    message.value = { text: t('policies.saved'), bad: false }
  } catch {
    message.value = { text: t('templates.policies.failed'), bad: true }
  } finally {
    adding.value = null
  }
}
function addStep() {
  draft.value.escalation.push({ atPercent: 50, notify: 'owner' })
}

// ---- Client tiers ----
const tierPattern = ref('')
const tierName = ref('')
const tierErrors = ref<Record<string, string[]>>({})
async function addTier() {
  tierErrors.value = {}
  try {
    await policiesApi.addTier(tierPattern.value, tierName.value)
    tierPattern.value = ''
    tierName.value = ''
    tiers.value = await policiesApi.tiers()
  } catch (e) {
    if (e instanceof ApiError && e.status === 400) tierErrors.value = e.fieldErrors
  }
}
async function removeTier(id: string) {
  await policiesApi.removeTier(id)
  tiers.value = await policiesApi.tiers()
}
const tierChoices = computed(() => options.value?.tiers ?? [])
</script>

<template>
  <p v-if="message" class="banner" :class="{ bad: message.bad }" role="status">{{ message.text }}</p>
  <PolicyTemplateGallery :templates="templates" :busy-key="adding" :can-add="admin" @add="addTemplate" @blank="edit(null)" />
  <div class="pol-layout">
    <section class="card list" :aria-label="t('policies.title')">
      <button v-for="p in policies" :key="p.id" class="pol" :class="{ on: p.id === selectedId }" type="button" @click="edit(p)">
        <span class="pol-head"><span class="pol-name">{{ p.name }}</span><span class="chip" :class="{ ok: p.status === 'on' }">{{ t(`policies.status.${p.status}`) }}</span></span>
        <span class="s">{{ summary(p) }}</span>
      </button>
      <p v-if="!policies.length" class="s none">{{ t('policies.none') }}</p>
      <button class="btn new" type="button" @click="edit(null)">{{ t('policies.new') }}</button>
    </section>

    <form v-if="showEditor" class="card editor" :aria-label="t('policies.edit')" @submit.prevent="save()">
      <div class="ed-head">
        <h2 class="h2">{{ draft.name || t('policies.untitled') }}</h2>
        <span v-if="stats" class="s">{{ stats }}</span>
        <span class="spacer"></span>
        <button v-if="!isNew && draft.status === 'on'" class="btn" type="button" :disabled="busy" @click="save('off')">{{ t('policies.disable') }}</button>
        <button v-else-if="!isNew" class="btn" type="button" :disabled="busy" @click="save('on')">{{ t('policies.enable') }}</button>
        <button class="btn pri" type="submit" :disabled="busy">{{ t('policies.save') }}</button>
      </div>

      <div class="grid">
        <label class="field">{{ t('policies.name') }}<input v-model="draft.name" required maxlength="200" /><small v-if="errors.name" class="error">{{ errors.name[0] }}</small></label>
        <label class="field">{{ t('policies.statusLabel') }}
          <select v-model="draft.status"><option v-for="s in ['draft', 'on', 'off']" :key="s" :value="s">{{ t(`policies.status.${s}`) }}</option></select>
        </label>
      </div>

      <p class="sec">{{ t('policies.trigger') }}</p>
      <div class="grid">
        <label class="field">{{ t('policies.source') }}
          <select v-model="draft.source"><option v-for="s in triggerSources" :key="s" :value="s">{{ t(`policies.sources.${s}`) }}</option></select>
        </label>
        <label v-if="isMail" class="field">{{ t('policies.clients') }}
          <select v-model="draft.clientTier">
            <option :value="null">{{ t('policies.allClients') }}</option>
            <option v-for="tier in tierChoices" :key="tier" :value="tier">{{ t('policies.tierIs', { tier }) }}</option>
          </select>
        </label>
        <label v-if="draft.source === 'sharedInbox'" class="field">{{ t('policies.sharedInbox') }}
          <select v-model="draft.sharedInboxConnectionId">
            <option :value="null">{{ t('policies.anyInbox') }}</option>
            <option v-for="i in options?.sharedInboxes ?? []" :key="i.id" :value="i.id">{{ i.name }}</option>
          </select>
        </label>
        <label v-if="isMail" class="field">{{ t('policies.senders') }}<input v-model="senders" dir="ltr" :placeholder="t('policies.sendersPlaceholder')" />
          <small class="hint">{{ t('policies.sendersHint') }}</small><small v-if="errors.senderFilters" class="error">{{ errors.senderFilters[0] }}</small>
        </label>
      </div>
      <label v-if="isMail" class="tog"><input v-model="draft.checkWording" type="checkbox" /><span>{{ t('policies.checkWording') }} <span class="hint">{{ t('policies.metered') }}</span></span></label>
      <div v-if="draft.source === 'webhook' && selected" class="hook">
        <div v-if="selected.webhookPath" class="code">POST {{ selected.webhookPath }}</div>
        <div v-if="secret" class="banner">{{ t('policies.secretOnce') }} {{ t('templates.policies.secretHint') }}<div class="code">{{ secret }}</div></div>
        <div class="row-btns">
          <span class="s">{{ selected.hasWebhookSecret ? t('policies.hasSecret') : t('policies.noSecret') }}</span>
          <button class="btn sm" type="button" @click="rotate">{{ t('policies.rotate') }}</button>
        </div>
      </div>

      <p class="sec">{{ t('policies.whoWhen') }}</p>
      <div class="grid">
        <label class="field">{{ t('policies.assignTo') }}
          <select v-model="draft.assignment"><option v-for="a in assignmentStrategies" :key="a" :value="a">{{ t(`policies.assignments.${a}`) }}</option></select>
        </label>
        <label v-if="draft.assignment === 'namedPerson'" class="field">{{ t('policies.person') }}
          <select v-model="draft.namedUserId"><option :value="null">—</option><option v-for="p in options?.people ?? []" :key="p.id" :value="p.id">{{ p.name }}</option></select>
          <small v-if="errors.namedUserId" class="error">{{ errors.namedUserId[0] }}</small>
        </label>
        <label v-if="draft.assignment === 'byRole'" class="field">{{ t('policies.role') }}
          <select v-model="draft.eligibleRole"><option :value="null">—</option><option v-for="r in options?.roles ?? []" :key="r" :value="r">{{ r }}</option></select>
          <small v-if="errors.eligibleRole" class="error">{{ errors.eligibleRole[0] }}</small>
        </label>
        <label class="field">{{ t('policies.backup') }}
          <select v-model="draft.backupUserId"><option :value="null">{{ t('policies.noBackup') }}</option><option v-for="p in options?.people ?? []" :key="p.id" :value="p.id">{{ p.name }}</option></select>
        </label>
        <label class="field">{{ t('policies.target') }}<input v-model="target" required :placeholder="t('policies.targetPlaceholder')" /><small v-if="errors.targetMinutes" class="error">{{ errors.targetMinutes[0] }}</small></label>
        <label class="field">{{ t('policies.deadline') }}<input v-model="deadline" required :placeholder="t('policies.deadlinePlaceholder')" /><small v-if="errors.deadlineMinutes" class="error">{{ errors.deadlineMinutes[0] }}</small></label>
        <label class="field">{{ t('policies.clock') }}
          <select v-model="draft.clock"><option v-for="c in policyClocks" :key="c" :value="c">{{ t(`policies.clocks.${c}`) }}</option></select>
          <small class="hint">{{ t('policies.clockHint') }}</small>
        </label>
        <label class="field">{{ t('policies.effort') }}<input v-model="effort" :placeholder="t('policies.effortPlaceholder')" /><small v-if="errors.taskEffortSeconds" class="error">{{ errors.taskEffortSeconds[0] }}</small></label>
        <label class="field">{{ t('policies.minBlock') }}<input v-model.number="draft.taskMinBlockMinutes" type="number" min="5" max="240" /><small v-if="errors.taskMinBlockMinutes" class="error">{{ errors.taskMinBlockMinutes[0] }}</small></label>
        <label class="field">{{ t('policies.context') }}
          <select v-model="draft.taskContextId"><option :value="null">—</option><option v-for="c in options?.contexts ?? []" :key="c.id" :value="c.id">{{ c.name }}</option></select>
        </label>
      </div>

      <p class="sec">{{ t('policies.escalation') }}</p>
      <div class="esc">
        <div><b>{{ t('policies.atTarget') }}</b><span>{{ t('policies.atTargetText') }}</span></div>
        <div v-for="(step, i) in draft.escalation" :key="i" class="step">
          <b><input v-model.number="step.atPercent" class="pct" type="number" min="0" max="100" :aria-label="t('policies.percent')" />{{ t('policies.ofDeadline') }}</b>
          <span class="step-to">
            <select v-model="step.notify" :aria-label="t('policies.notify')"><option v-for="a in escalationAudiences" :key="a" :value="a">{{ t(`policies.audiences.${a}`) }}</option></select>
            <button class="link" type="button" @click="draft.escalation.splice(i, 1)">{{ t('policies.removeStep') }}</button>
          </span>
        </div>
        <div><b>{{ t('policies.atDeadline') }}</b><span>{{ t('policies.atDeadlineText') }}</span></div>
        <div><b>{{ t('policies.pastWindow') }}</b><span>{{ t('policies.pastWindowText') }}</span></div>
        <div><b>{{ t('policies.noRoom') }}</b><span>{{ t('policies.noRoomText') }}</span></div>
      </div>
      <small v-if="errors.escalation" class="error">{{ errors.escalation[0] }}</small>
      <small v-if="errors.people" class="error">{{ errors.people[0] }}</small>
      <div class="row-btns">
        <button class="btn sm" type="button" @click="addStep">{{ t('policies.addStep') }}</button>
        <span class="spacer"></span>
        <button v-if="!isNew" class="link danger" type="button" @click="remove">{{ t('policies.delete') }}</button>
      </div>
    </form>
  </div>

  <section class="card tiers" :aria-label="t('policies.tiersTitle')">
    <p class="ch">{{ t('policies.tiersTitle') }}</p>
    <p class="s">{{ t('policies.tiersIntro') }}</p>
    <p v-if="tiers?.crm.connected" class="s">{{ t('policies.crmTier', { field: tiers.crm.tierField ?? '—', companies: tiers.crm.companies, people: tiers.crm.people }) }}</p>
    <p v-else class="s">{{ t('policies.noCrm') }} <RouterLink :to="{ name: 'settings-connections' }">{{ t('policies.connectCrm') }}</RouterLink></p>
    <div v-for="r in tiers?.rules ?? []" :key="r.id" class="kv">
      <span dir="ltr" class="pattern">{{ r.pattern }}</span>
      <span class="tier-end"><span class="chip">{{ r.tier }}</span><button class="link" type="button" @click="removeTier(r.id)">{{ t('policies.removeTier') }}</button></span>
    </div>
    <form class="row tier-form" @submit.prevent="addTier">
      <label class="field">{{ t('policies.tierPattern') }}<input v-model="tierPattern" required dir="ltr" :placeholder="t('policies.tierPatternPlaceholder')" /><small v-if="tierErrors.pattern" class="error">{{ tierErrors.pattern[0] }}</small></label>
      <label class="field">{{ t('policies.tierName') }}<input v-model="tierName" required list="tier-names" :placeholder="t('policies.tierNamePlaceholder')" /><small v-if="tierErrors.tier" class="error">{{ tierErrors.tier[0] }}</small></label>
      <datalist id="tier-names"><option v-for="tier in tierChoices" :key="tier" :value="tier"></option></datalist>
      <div class="tier-add"><button class="btn" type="submit">{{ t('policies.addTier') }}</button></div>
    </form>
  </section>
</template>

<style scoped>
.pol-layout { display: flex; flex-wrap: wrap; gap: 20px; align-items: flex-start; }
.list { flex: 1 1 280px; max-inline-size: 340px; padding: 8px; display: flex; flex-direction: column; gap: 2px; }
.pol { display: flex; flex-direction: column; gap: 2px; padding: 12px; border-radius: var(--radius-sm); text-align: start; color: var(--ink); border: 1px solid transparent; background: none; font: inherit; cursor: pointer; }
.pol:hover { background: #fafafa; }
.pol.on { background: var(--line-soft); border-color: var(--line); }
.pol-head { display: flex; gap: 8px; align-items: center; font-weight: 600; }
.pol-head .chip { margin-inline-start: auto; block-size: 20px; padding-inline: 6px; font-size: 11px; }
.none { padding: 12px; margin: 0; }
.new { margin: 8px; }
.editor { flex: 3 1 520px; min-inline-size: 0; padding: 24px; display: flex; flex-direction: column; gap: 18px; }
.ed-head { display: flex; flex-wrap: wrap; align-items: center; gap: 12px; }
.h2 { margin: 0; font-size: 18px; }
.editor .sec { margin: 0; }
.grid { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 14px 16px; }
.field input, .field select { inline-size: 100%; block-size: 38px; }
.hint { font-weight: 400; font-size: 12px; color: var(--muted); }
.tog { display: flex; align-items: center; gap: 10px; font-size: 13px; }
.tog input { inline-size: 16px; block-size: 16px; }
.hook { display: flex; flex-direction: column; gap: 8px; }
.hook .banner { margin: 0; display: flex; flex-direction: column; gap: 6px; }
.row-btns { display: flex; flex-wrap: wrap; align-items: center; gap: 8px; }
.esc { display: flex; flex-direction: column; border: 1px solid var(--line); border-radius: 10px; overflow: hidden; }
.esc > div { display: flex; flex-wrap: wrap; gap: 12px; padding: 10px 12px; border-block-start: 1px solid var(--line-soft); font-size: 13px; align-items: center; }
.esc > div:first-child { border-block-start: 0; }
.esc b { inline-size: 150px; flex: none; font-weight: 600; display: inline-flex; align-items: center; gap: 6px; }
.pct { inline-size: 56px; block-size: 30px; border: 1px solid var(--line-2); border-radius: 6px; padding-inline: 6px; font: inherit; }
.step-to { display: inline-flex; gap: 10px; align-items: center; }
.step-to select { block-size: 30px; border: 1px solid var(--line-2); border-radius: 6px; font: inherit; font-size: 13px; background: var(--surface); }
.step-to .link, .row-btns .link { margin: 0; }
.danger { color: var(--error); }
.tiers { margin-block-start: 20px; display: flex; flex-direction: column; gap: 8px; }
.tiers .s { margin: 0; }
.pattern { font-family: ui-monospace, Menlo, monospace; font-size: 12px; }
.tier-end { display: inline-flex; gap: 10px; align-items: center; }
.tier-end .link { margin: 0; }
.tier-form { align-items: flex-end; margin-block-start: 8px; }
.tier-add { padding-block-end: 2px; }
@media (max-width: 720px) {
  .list { max-inline-size: none; }
  .editor { padding: 16px; }
  .grid { grid-template-columns: minmax(0, 1fr); }
  .esc b { inline-size: auto; }
}
</style>
