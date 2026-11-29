<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import type { RouteLocationRaw } from 'vue-router'
import { aiApi } from '../../api/ai'
import { incomingApi } from '../../api/incoming'
import { policiesApi } from '../../api/policies'
import { templatesApi } from '../../api/templates'

/**
 * Wizard step "Start": what is ready (sources connected, AI on, team template, policies active), each with a link
 * to finish it when it was skipped, and Go to Today. The wizard view does the finishing (marks setup done).
 */
const props = defineProps<{ admin: boolean; template: string | null }>()
const emit = defineEmits<{ finish: [] }>()
const { t } = useI18n()

const connected = ref<number | null>(null)
const aiOn = ref<boolean | null>(null)
const policiesOn = ref<number | null>(null)
const templateName = ref<string | null>(null)

onMounted(async () => {
  const [sources, providers, policies, templates] = await Promise.all([
    incomingApi.sourcesStatus().catch(() => null),
    props.admin ? aiApi.providers().catch(() => null) : Promise.resolve(null),
    props.admin ? policiesApi.list().catch(() => null) : Promise.resolve(null),
    props.admin && props.template ? templatesApi.list().catch(() => null) : Promise.resolve(null),
  ])
  connected.value = sources ? sources.sources.filter((s) => s.connected).length : 0
  aiOn.value = !!providers?.some((p) => p.enabled && p.keyStatus !== 'rejected')
  policiesOn.value = policies ? policies.filter((p) => p.status === 'on').length : 0
  templateName.value = templates?.teams.find((x) => x.key === props.template)?.name ?? props.template
})

interface Row {
  key: string
  label: string
  ready: boolean
  value: string
  finish: RouteLocationRaw
}

const step = (s: string): RouteLocationRaw => ({ name: 'setup-step', params: { step: s } })
const rows = computed<Row[]>(() => {
  const list: Row[] = [
    { key: 'sources', label: t('setup.wizard.start.sources'), ready: !!connected.value, value: t('setup.wizard.start.sourcesValue', { n: connected.value ?? 0 }), finish: step('connect') },
  ]
  if (props.admin) {
    list.push(
      { key: 'ai', label: t('setup.wizard.start.ai'), ready: !!aiOn.value, value: t('setup.wizard.start.aiOn'), finish: step('ai') },
      { key: 'template', label: t('setup.wizard.start.template'), ready: !!props.template, value: templateName.value ?? '', finish: step('week') },
      { key: 'policies', label: t('setup.wizard.start.policies'), ready: !!policiesOn.value, value: t('setup.wizard.start.policiesValue', { n: policiesOn.value ?? 0 }), finish: { name: 'settings-policies' } },
    )
  }
  return list
})
const loaded = computed(() => connected.value !== null)

defineExpose({ save: async () => true })
</script>

<template>
  <div class="start">
    <div>
      <h1 class="h1">{{ t('setup.wizard.start.title') }}</h1>
      <p class="muted lead">{{ t('setup.wizard.start.lead') }}</p>
    </div>
    <ul v-if="loaded" class="ready">
      <li v-for="r in rows" :key="r.key" :class="{ ok: r.ready }" :data-row="r.key">
        <span class="mark" aria-hidden="true">{{ r.ready ? '✓' : '·' }}</span>
        <span class="lbl">{{ r.label }}</span>
        <span v-if="r.ready" class="chip ok">{{ r.value }}</span>
        <template v-else>
          <span class="chip">{{ t('setup.wizard.start.notYet') }}</span>
          <RouterLink class="fin" :to="r.finish">{{ t('setup.wizard.start.finish') }}</RouterLink>
        </template>
      </li>
    </ul>
    <p v-else class="s">{{ t('common.loading') }}</p>
    <div><button class="btn pri lg" type="button" @click="emit('finish')">{{ t('setup.wizard.start.go') }}</button></div>
  </div>
</template>

<style scoped>
.start { display: flex; flex-direction: column; gap: 20px; }
.lead { margin: 6px 0 0; }
.ready { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; border: 1px solid var(--line); border-radius: var(--radius); overflow: hidden; }
.ready li { display: flex; flex-wrap: wrap; align-items: center; gap: 10px; padding-block: 12px; padding-inline: 14px; border-block-start: 1px solid var(--line-soft); }
.ready li:first-child { border-block-start: 0; }
.ready li.ok { background: var(--yes-bg); }
.mark { inline-size: 22px; block-size: 22px; border-radius: 50%; display: inline-flex; align-items: center; justify-content: center; font-size: 12px; font-weight: 700; background: var(--line-soft); color: var(--muted); flex: none; }
.ok .mark { background: var(--constant-line); color: #fff; }
.lbl { flex: 1 1 160px; font-weight: 500; }
.fin { font-size: 13px; }
</style>
