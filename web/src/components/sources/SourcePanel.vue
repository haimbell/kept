<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { loc, type ConnectionUpdate, type ConnectOptions, type ProviderInfo } from '../../api/sources'
import { ago, connectAction, stateChip } from '../../lib/connections'
import { canAddAnother, type Instance } from '../../lib/gallery'
import SampleBadge from '../sample/SampleBadge.vue'

/**
 * A source's drawer on Connections: every instance with its state, last sync or error, Sync now and Disconnect; the
 * next step (review and connect through consent, connect, Add another, or set up the missing app); and exactly what
 * Kept reads and never does. Admins get the app's setup in the `app` slot. A person's Google account also shows its
 * label (Work, Personal; editable) and its Private switch, and "Reconnect" signs in to that same account again.
 */
const props = withDefaults(
  defineProps<{
    info: ProviderInfo
    instances: Instance[]
    now?: Date
    /** The key of the action in flight: the provider or an instance id. */
    busy?: string | null
    note?: string | null
    appName?: string | null
    /** The viewer is an admin who can set up the missing app here: offer that instead of "ask your admin". */
    canSetUp?: boolean
    /** The real one is connected and a sample one is still beside it: offer to remove the sample. */
    sampleBeside?: boolean
    /** An admin on an org source: each instance links to its feed (what came in and where it landed). */
    feed?: boolean
  }>(),
  { now: () => new Date(), busy: null, note: null, appName: null, canSetUp: false, sampleBeside: false, feed: false },
)
const emit = defineEmits<{
  connect: [options?: ConnectOptions]
  sync: [instance: Instance]
  disconnect: [instance: Instance]
  update: [instance: Instance, update: ConnectionUpdate]
  setup: []
  removeSample: []
}>()
const { t, locale } = useI18n()

const action = computed(() => connectAction(props.info))
const name = computed(() => loc(props.info.name, locale.value))
const none = computed(() => props.instances.length === 0)
const another = computed(() => canAddAnother(props.info, props.instances))
const working = (i?: Instance) => props.busy === props.info.provider || (!!i && props.busy === i.id)
// "Add another account" for a person's Google source; "Add another" for anything else (a shared inbox).
const addLabel = computed(() => (props.instances.some((i) => i.account) ? t('gallery.addAccount') : t('gallery.addAnother')))
const consentQuery = (options: ConnectOptions) => ({
  provider: props.info.provider,
  ...(options.another ? { another: '1' } : {}),
  ...(options.account ? { account: options.account } : {}),
})

function rename(i: Instance, event: Event) {
  const label = (event.target as HTMLInputElement).value.trim()
  if (!label || label === i.account?.label) {
    ;(event.target as HTMLInputElement).value = i.account?.label ?? ''
    return
  }
  emit('update', i, { label })
}
</script>

<template>
  <div class="panel" :data-provider="info.provider">
    <p v-if="loc(info.summary, locale)" class="s lead">{{ loc(info.summary, locale) }}</p>

    <section v-if="!none" class="block">
      <h3 class="ch">{{ t('gallery.instances') }}</h3>
      <ul class="instances">
        <li v-for="i in instances" :key="i.id" class="inst" :data-state="i.state">
          <div class="row">
            <!-- A sample account is labelled Sample: the badge says it. -->
            <span v-if="i.account?.label && !i.sample" class="chip acct">{{ i.account.label }}</span>
            <span class="t name">{{ i.name }}</span>
            <SampleBadge v-if="i.sample" />
            <span v-if="i.account?.private" class="chip">{{ t('connections.account.privateChip') }}</span>
            <span class="chip" :class="stateChip(i.state).cls">{{ t(stateChip(i.state).key) }}</span>
          </div>
          <div class="s">
            <template v-if="i.state === 'needsAttention' && i.account">{{ t('connections.account.signInAgain', { account: i.name }) }}</template>
            <template v-else-if="i.state === 'needsAttention'">{{ t('connections.signInAgain') }}</template>
            <template v-else-if="i.lastSyncAt">{{ t('connections.lastSync', { when: ago(i.lastSyncAt, now, locale) }) }}</template>
            <template v-else>{{ t('connections.firstSync') }}</template>
          </div>
          <p v-if="i.error && i.error !== 'reconnect'" class="s err" role="alert">{{ t('connections.error', { error: i.error }) }}</p>
          <div v-if="i.today && i.today.received > 0" class="s">{{ t('connections.todayCounts', { received: i.today.received, created: i.today.created + i.today.linked }) }}</div>
          <div v-if="i.account" class="account">
            <label class="field">
              <span class="s">{{ t('connections.account.label') }}</span>
              <input type="text" maxlength="60" :value="i.account.label ?? ''" :disabled="working(i)"
                :aria-label="t('connections.account.labelFor', { account: i.name })" @change="rename(i, $event)" @keydown.enter.prevent="($event.target as HTMLInputElement).blur()" />
            </label>
            <label class="check">
              <input type="checkbox" :checked="i.account.private" :disabled="working(i)" @change="emit('update', i, { private: ($event.target as HTMLInputElement).checked })" />
              <span>{{ t('connections.account.private') }}</span>
            </label>
            <p class="s hint">{{ i.account.private ? t('connections.account.privateOn') : t('connections.account.privateOff') }}</p>
          </div>
          <div class="acts">
            <template v-if="i.state === 'needsAttention'">
              <RouterLink v-if="action === 'consent'" class="btn pri sm" :to="{ name: 'settings-consent', query: consentQuery({ account: i.account ? i.name : undefined }) }">
                {{ i.account ? t('connections.account.reconnect', { account: i.name }) : t('connections.reconnect') }}
              </RouterLink>
              <button v-else-if="action === 'connect'" class="btn pri sm" type="button" :disabled="working(i)" @click="emit('connect', i.account ? { account: i.name } : {})">
                {{ i.account ? t('connections.account.reconnect', { account: i.name }) : t('connections.reconnect') }}
              </button>
            </template>
            <button v-else class="btn sm" type="button" :disabled="working(i)" @click="emit('sync', i)">{{ t('connections.syncNow') }}</button>
            <RouterLink v-if="feed" class="btn sm" :to="{ name: 'settings-connection-feed', params: { id: i.id } }">{{ t('connectionFeed.open') }}</RouterLink>
            <button class="btn sm" type="button" :disabled="working(i)" @click="emit('disconnect', i)">{{ t('connections.disconnect') }}</button>
          </div>
        </li>
      </ul>
    </section>

    <div v-if="sampleBeside" class="beside" role="status">
      <p class="s">{{ t('sample.beside', { name }) }}</p>
      <button class="btn sm" type="button" :disabled="working()" @click="emit('removeSample')">{{ t('sample.removeOne', { name }) }}</button>
    </div>

    <div v-if="none || another" class="next">
      <p v-if="note && none" class="s">{{ note }}</p>
      <div class="acts">
        <RouterLink v-if="action === 'consent'" class="btn pri" :to="{ name: 'settings-consent', query: consentQuery({ another }) }">
          {{ another ? addLabel : t('connections.reviewAndConnect') }}
        </RouterLink>
        <button v-else-if="action === 'connect'" class="btn pri" type="button" :disabled="working()" @click="emit('connect', another ? { another: true } : {})">
          {{ another ? addLabel : t('connections.connect') }}
        </button>
        <button v-else-if="action === 'unavailable' && canSetUp" class="btn pri" type="button" @click="emit('setup')">{{ t('connections.setUpApp', { app: appName ?? name }) }}</button>
        <span v-else-if="action === 'unavailable'" class="s">{{ t('connections.appMissing', { app: appName ?? name }) }}</span>
      </div>
    </div>

    <section v-if="info.reads.length" class="block reads">
      <h3 class="ch">{{ t('gallery.reads') }}</h3>
      <ul><li v-for="(r, i) in info.reads" :key="i">{{ loc(r, locale) }}</li></ul>
    </section>
    <section v-if="info.never.length" class="block never">
      <h3 class="ch">{{ t('gallery.never') }}</h3>
      <ul><li v-for="(r, i) in info.never" :key="i">{{ loc(r, locale) }}</li></ul>
    </section>

    <slot name="app" />
  </div>
</template>

<style scoped>
.panel { display: flex; flex-direction: column; gap: 16px; }
.lead { margin: 0; font-size: 13px; }
.block .ch { margin-block-end: 8px; }
.instances { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 8px; }
.inst { background: var(--surface); border: 1px solid var(--line); border-inline-start: 3px solid var(--ok-ink); border-radius: var(--radius-sm); padding: 12px; display: flex; flex-direction: column; gap: 6px; }
.inst[data-state='error'], .inst[data-state='needsAttention'] { border-inline-start-color: var(--error); }
.row { display: flex; align-items: center; gap: 8px; }
.name { flex: 1 1 auto; min-inline-size: 0; overflow-wrap: anywhere; }
.err { color: var(--error); margin: 0; overflow-wrap: anywhere; }
.account { display: flex; flex-wrap: wrap; align-items: center; gap: 8px 16px; }
.account .field { flex-direction: row; align-items: center; gap: 8px; }
.account .field input { inline-size: 12em; max-inline-size: 100%; }
.account .check { display: inline-flex; align-items: center; gap: 6px; font-size: 13px; }
.account .hint { flex-basis: 100%; margin: 0; }
.acts { display: flex; flex-wrap: wrap; gap: 8px; align-items: center; }
.acts:empty, .next:empty { display: none; }
.next .s { margin: 0 0 8px; }
.beside { display: flex; flex-direction: column; gap: 8px; align-items: flex-start; padding: 12px; border: 1px dashed var(--accent-line); border-radius: var(--radius-sm); background: var(--accent-soft); }
.beside .s { margin: 0; }
.reads ul, .never ul { margin: 0; padding-inline-start: 18px; display: flex; flex-direction: column; gap: 4px; font-size: 13px; }
.reads li::marker { color: var(--ok-ink); }
.never li::marker { color: var(--error); }
</style>
