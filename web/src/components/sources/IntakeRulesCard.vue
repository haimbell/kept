<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { incomingApi, type IntakeRule } from '../../api/incoming'
import { useProviders } from '../../composables/useProviders'
import { ruleWhere } from '../../lib/incoming'

/**
 * Ignored (on Connections): the person's own intake rules, made by "Not relevant" and "Not now" on a task or in the
 * Incoming feed, or by the ignore_kind chatbot tool. Each says what it skips (or plans for later) and can be removed,
 * so one tap of "things like this" is never permanent. Rules are private to their owner.
 */
const { t } = useI18n()
const providers = useProviders()
const rules = ref<IntakeRule[] | null>(null)
const failed = ref(false)
const busy = ref<string | null>(null)

async function load() {
  try {
    rules.value = await incomingApi.rules()
    failed.value = false
  } catch {
    failed.value = true
  }
}
onMounted(load)

async function remove(rule: IntakeRule) {
  busy.value = rule.id
  try {
    await incomingApi.deleteRule(rule.id)
    rules.value = rules.value?.filter((r) => r.id !== rule.id) ?? null
  } catch {
    failed.value = true
  } finally {
    busy.value = null
  }
}

function line(rule: IntakeRule): string {
  const what = rule.kind ? t(`incoming.rules.kinds.${rule.kind}`) : t('incoming.rules.kinds.any')
  const where = ruleWhere(rule)
  return t('incoming.rules.line', {
    source: providers.name(rule.provider),
    what,
    where: where ? t(`incoming.rules.${where.key}`, where.values) : '',
  }).trim()
}
</script>

<template>
  <section class="group" data-testid="intake-rules">
    <h2 class="sec">{{ t('incoming.rules.title') }}</h2>
    <div class="card">
      <p class="s intro">{{ t('incoming.rules.intro') }}</p>
      <p v-if="failed" class="error s" role="alert">{{ t('incoming.rules.failed') }} <button class="link" type="button" @click="load">{{ t('common.retry') }}</button></p>
      <p v-else-if="!rules" class="s">{{ t('common.loading') }}</p>
      <p v-else-if="!rules.length" class="s">{{ t('incoming.rules.empty') }}</p>
      <ul v-else class="rules">
        <li v-for="rule in rules" :key="rule.id">
          <span class="chip" :class="rule.action">{{ t(`incoming.rules.badge.${rule.action}`) }}</span>
          <span class="what">{{ line(rule) }}</span>
          <button class="btn sm" type="button" :disabled="busy === rule.id" :aria-label="t('incoming.rules.removeLabel', { rule: line(rule) })" @click="remove(rule)">
            {{ t('incoming.rules.remove') }}
          </button>
        </li>
      </ul>
    </div>
  </section>
</template>

<style scoped>
.sec { margin-block: 0 14px; }
.intro { margin: 0 0 12px; }
.rules { list-style: none; margin: 0; padding: 0; }
.rules li { display: flex; align-items: center; gap: 10px; padding-block: 8px; border-block-start: 1px solid var(--line-soft); }
.rules li:first-child { border-block-start: 0; }
.what { flex: 1 1 0; min-inline-size: 0; overflow-wrap: anywhere; }
.rules .chip { flex: none; min-inline-size: 64px; justify-content: center; }
.chip.ignore { background: var(--neutral-bg); color: var(--neutral-ink); }
.chip.later { background: var(--accent-soft); color: var(--accent-ink); }
</style>
