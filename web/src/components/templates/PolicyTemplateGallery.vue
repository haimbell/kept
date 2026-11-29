<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import type { TriggerSource } from '../../api/policies'
import type { PolicyTemplate } from '../../api/templates'
import { formatMinutes } from '../../lib/time'
import Icon, { type IconName } from '../Icon.vue'

/** "Add from template": a card per ready-made policy, coloured by its source, with Add or Added. */
defineProps<{ templates: PolicyTemplate[]; busyKey: string | null; canAdd: boolean }>()
const emit = defineEmits<{ add: [key: string]; blank: [] }>()
const { t, locale } = useI18n()

const icons: Record<TriggerSource, IconName> = { mailbox: 'email', sharedInbox: 'inbox', slack: 'chat', webhook: 'webhook' }
const timing = (p: PolicyTemplate) =>
  [t('policies.summaryTarget', { d: formatMinutes(p.fields.targetMinutes, locale.value) }), t('policies.summaryDeadline', { d: formatMinutes(p.fields.deadlineMinutes, locale.value) })].join(' · ')
</script>

<template>
  <section class="card gallery" :aria-label="t('templates.policies.title')">
    <div class="g-head">
      <div>
        <p class="ch">{{ t('templates.policies.title') }}</p>
        <p class="s">{{ t('templates.policies.intro') }}</p>
      </div>
      <button v-if="canAdd" class="btn sm" type="button" @click="emit('blank')">{{ t('templates.policies.blank') }}</button>
    </div>
    <div class="cards">
      <article v-for="p in templates" :key="p.key" class="tpl" :data-source="p.fields.source" :data-key="p.key">
        <span class="src"><Icon :name="icons[p.fields.source]" :stroke="2" />{{ t(`templates.source.${p.fields.source}`) }}</span>
        <b class="nm">{{ p.name }}</b>
        <span class="ds">{{ p.description }}</span>
        <span class="s">{{ timing(p) }}</span>
        <span class="act">
          <span v-if="p.applied" class="chip ok">{{ t('templates.policies.added') }}</span>
          <button v-else-if="canAdd" class="btn sm pri" type="button" :disabled="busyKey !== null" @click="emit('add', p.key)">
            {{ busyKey === p.key ? t('templates.policies.adding') : t('templates.policies.add') }}
          </button>
        </span>
      </article>
    </div>
    <p v-if="!canAdd" class="s">{{ t('templates.policies.adminOnly') }}</p>
  </section>
</template>

<style scoped>
.gallery { display: flex; flex-direction: column; gap: 14px; margin-block-end: 20px; }
.g-head { display: flex; flex-wrap: wrap; gap: 12px; align-items: flex-start; justify-content: space-between; }
.g-head .ch { margin-block-end: 4px; }
.g-head .s { margin: 0; }
.cards { display: grid; grid-template-columns: repeat(auto-fill, minmax(min(100%, 220px), 1fr)); gap: 12px; }
.tpl {
  --tone-bg: var(--deadline-bg);
  --tone-line: var(--deadline-line);
  display: flex; flex-direction: column; gap: 6px; padding: 14px; border-radius: var(--radius-sm);
  border: 1px solid var(--line); border-block-start: 4px solid var(--tone-line); background: linear-gradient(var(--tone-bg), var(--surface) 70%);
}
.tpl[data-source='sharedInbox'] { --tone-bg: var(--constant-bg); --tone-line: var(--constant-line); }
.tpl[data-source='slack'] { --tone-bg: var(--client-bg); --tone-line: var(--client-line); }
.tpl[data-source='webhook'] { --tone-bg: var(--shoulder-b); --tone-line: var(--shoulder-line); }
.src { display: inline-flex; align-items: center; gap: 6px; font-size: 12px; font-weight: 600; color: var(--tone-line); }
.src svg { inline-size: 14px; block-size: 14px; }
.nm { font-size: 14px; }
.ds { font-size: 13px; color: var(--ink-2); flex: 1; }
.act { display: flex; justify-content: flex-end; margin-block-start: 4px; }
</style>
