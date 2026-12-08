<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { loc, type AppAssist } from '../../api/sources'
import { linkify } from '../../lib/gallery'
import Icon from '../Icon.vue'

/**
 * The fastest way to register an OAuth app with its provider: one big primary action (Slack's prefilled manifest,
 * GitHub's one-click manifest post, or the first console page), the time it takes, the numbered steps with their links,
 * and each value to paste with a copy button. The credential form follows it in ConnectorAppCard.
 */
const props = defineProps<{ assist: AppAssist; provider: string }>()
const emit = defineEmits<{ copy: [text: string] }>()
const { t, locale } = useI18n()

/**
 * manifestPost goes to Kept's own start endpoint, in this tab; the others open the provider beside Kept. GitHub's app is
 * private, so it installs only on its owner: the organisation whose repositories Kept tracks goes along as ?org=.
 */
const owner = ref('')
const ownerLogin = computed(() => owner.value.trim().replace(/^@/, ''))
const href = computed(() => {
  if (props.assist.kind !== 'manifestPost') return props.assist.url ?? null
  if (!props.assist.startPath) return null
  return ownerLogin.value ? `${props.assist.startPath}?org=${encodeURIComponent(ownerLogin.value)}` : props.assist.startPath
})
const external = computed(() => props.assist.kind !== 'manifestPost')
</script>

<template>
  <div class="assist" :data-kind="assist.kind">
    <label v-if="assist.kind === 'manifestPost'" class="field">
      {{ t('gallery.assist.owner', { provider }) }}
      <input v-model="owner" type="text" dir="ltr" autocomplete="off" spellcheck="false" :placeholder="t('gallery.assist.ownerPlaceholder')" />
      <small class="s">{{ t('gallery.assist.ownerHint') }}</small>
    </label>
    <div class="top">
      <a v-if="href" class="btn pri lg go" :href="href" v-bind="external ? { target: '_blank', rel: 'noopener noreferrer' } : {}">
        {{ t(`gallery.assist.primary.${assist.kind}`, { provider }) }}
      </a>
      <span class="chip due time">{{ t(`gallery.assist.time.${assist.kind}`) }}</span>
    </div>

    <ol v-if="assist.steps.length" class="steps" :aria-label="t('gallery.assist.steps')">
      <li v-for="(step, i) in assist.steps" :key="i">
        <template v-for="(part, j) in linkify(loc(step, locale))" :key="j">
          <a v-if="part.href" :href="part.href" target="_blank" rel="noopener noreferrer" dir="ltr">{{ part.text }}</a>
          <template v-else>{{ part.text }}</template>
        </template>
      </li>
    </ol>

    <div v-if="assist.values.length" class="values">
      <div class="s">{{ t('gallery.assist.values') }}</div>
      <div v-for="(v, i) in assist.values" :key="i" class="value">
        <span class="label">{{ loc(v.label, locale) }}</span>
        <div class="code-row">
          <div class="code" dir="ltr">{{ v.value }}</div>
          <button class="btn sm" type="button" :data-copy="v.value" :aria-label="t('gallery.assist.copyValue', { label: loc(v.label, locale) })"
            :title="t('connections.copy')" @click="emit('copy', v.value)"><Icon name="copy" /></button>
        </div>
      </div>
    </div>
    <div class="s then">{{ t('gallery.assist.then') }}</div>
  </div>
</template>

<style scoped>
.assist { display: flex; flex-direction: column; gap: 12px; min-inline-size: 0; }
.top { display: flex; flex-wrap: wrap; align-items: center; gap: 10px; }
.go { background: var(--brand, var(--ink)); border-color: var(--brand, var(--ink)); white-space: normal; text-align: center; block-size: auto; min-block-size: 40px; padding-block: 8px; }
.go:hover { color: #fff; filter: brightness(1.1); background: var(--brand, var(--ink)); }
.steps { margin: 0; padding-inline-start: 0; list-style: none; counter-reset: step; display: flex; flex-direction: column; gap: 8px; font-size: 13px; }
.steps li { counter-increment: step; display: flex; gap: 10px; overflow-wrap: anywhere; }
.steps li::before {
  content: counter(step); flex: none; inline-size: 22px; block-size: 22px; border-radius: 999px; display: inline-flex; align-items: center; justify-content: center;
  background: var(--brand-bg, var(--due-bg)); color: var(--brand, var(--due-ink)); font-weight: 700; font-size: 12px;
}
.values { display: flex; flex-direction: column; gap: 8px; min-inline-size: 0; }
.value { display: flex; flex-direction: column; gap: 4px; min-inline-size: 0; }
.label { font-size: 12px; font-weight: 600; color: var(--ink-2); }
.code-row { display: flex; gap: 6px; align-items: center; min-inline-size: 0; }
.code-row .code { flex: 1 1 auto; min-inline-size: 0; white-space: normal; overflow-wrap: anywhere; }
.then { font-weight: 600; color: var(--ink-2); }
</style>
