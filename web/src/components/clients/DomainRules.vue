<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { clientsApi, type Tier, type TierRule } from '../../api/clients'
import { ApiError } from '../../api/http'
import TierChip from './TierChip.vue'

/**
 * Advanced: match by email domain. Rules map a domain or an address to a tier: the fallback for senders the CRM
 * doesn't know, and the only source when no CRM is connected. A CRM field and a pick in Kept both beat them.
 */
const props = withDefaults(defineProps<{ tiers: Tier[]; open?: boolean }>(), { open: false })
const emit = defineEmits<{ changed: [] }>()
const { t } = useI18n()

const rules = ref<TierRule[]>([])
const pattern = ref('')
const tier = ref('')
const errors = ref<Record<string, string[]>>({})

const load = async () => (rules.value = await clientsApi.rules())
onMounted(() => void load().catch(() => undefined))

async function add() {
  errors.value = {}
  try {
    await clientsApi.addRule(pattern.value, tier.value || props.tiers[0]?.name || '')
    pattern.value = ''
    await load()
    emit('changed')
  } catch (e) {
    if (e instanceof ApiError && e.status === 400) errors.value = e.fieldErrors
  }
}
async function remove(id: string) {
  await clientsApi.removeRule(id)
  await load()
  emit('changed')
}
</script>

<template>
  <details class="card rules" :open="open">
    <summary>{{ t('clients.rules.title') }} <span class="s">· {{ t('clients.rules.count', { n: rules.length }, rules.length) }}</span></summary>
    <p class="s">{{ t('clients.rules.intro') }}</p>
    <div v-for="r in rules" :key="r.id" class="kv">
      <span dir="ltr" class="pattern">{{ r.pattern }}</span>
      <span class="end"><TierChip :tiers="tiers" :name="r.tier" /><button class="link" type="button" @click="remove(r.id)">{{ t('clients.rules.remove') }}</button></span>
    </div>
    <form class="row rule-form" @submit.prevent="add">
      <label class="field">{{ t('clients.rules.pattern') }}<input v-model="pattern" required dir="ltr" :placeholder="t('clients.rules.patternPlaceholder')" /><small v-if="errors.pattern" class="error">{{ errors.pattern[0] }}</small></label>
      <label class="field">{{ t('clients.rules.tier') }}
        <select v-model="tier"><option v-for="x in tiers" :key="x.id" :value="x.name">{{ x.name }}</option></select>
        <small v-if="errors.tier" class="error">{{ errors.tier[0] }}</small>
      </label>
      <div class="rule-add"><button class="btn" type="submit">{{ t('clients.rules.add') }}</button></div>
    </form>
  </details>
</template>

<style scoped>
.rules summary { cursor: pointer; font-weight: 600; }
.rules[open] summary { margin-block-end: 8px; }
.rules > .s { margin: 0 0 8px; }
.pattern { font-family: ui-monospace, Menlo, monospace; font-size: 12px; }
.end { display: inline-flex; gap: 10px; align-items: center; }
.end .link { margin: 0; }
.rule-form { align-items: flex-end; margin-block-start: 8px; }
.rule-add { padding-block-end: 2px; }
</style>
