<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { sampleApi, type SampleStatus } from '../../api/sample'
import { removalLines } from '../../lib/sample'
import SampleBadge from './SampleBadge.vue'

/**
 * "Try with sample data" on My connections: one click connects sample Calendar, Gmail, Slack, GitHub and a sample CRM
 * for the person, and their items come in through intake like real ones. While it is on, the card says so and offers
 * "Remove sample data", which first lists exactly what it deletes.
 */
const props = withDefaults(defineProps<{ initial?: SampleStatus | null }>(), { initial: null })
const emit = defineEmits<{ changed: [] }>()
const { t } = useI18n()

const status = ref<SampleStatus | null>(props.initial)
const busy = ref<'start' | 'remove' | null>(null)
const message = ref<{ text: string; bad: boolean } | null>(null)
const on = computed(() => !!status.value?.on)

onMounted(async () => {
  if (!status.value) status.value = await sampleApi.status().catch(() => null)
})

async function start() {
  busy.value = 'start'
  message.value = null
  try {
    status.value = await sampleApi.start()
    message.value = { text: t('sample.started'), bad: false }
    emit('changed')
  } catch {
    message.value = { text: t('sample.failed'), bad: true }
  } finally {
    busy.value = null
  }
}

async function remove() {
  busy.value = 'remove'
  message.value = null
  try {
    const counts = await sampleApi.preview()
    const lines = removalLines(counts).map(([key, n]) => `• ${t(key, n)}`).join('\n')
    if (!window.confirm(t('sample.confirmRemove', { lines }))) return
    await sampleApi.remove()
    status.value = await sampleApi.status().catch(() => null)
    message.value = { text: t('sample.removed'), bad: false }
    emit('changed')
  } catch {
    message.value = { text: t('sample.failed'), bad: true }
  } finally {
    busy.value = null
  }
}
</script>

<template>
  <section class="card sample-card" :data-on="on ? 'true' : 'false'">
    <div class="head">
      <h2 class="ch">{{ on ? t('sample.on') : t('sample.title') }}</h2>
      <SampleBadge v-if="on" />
    </div>
    <p class="s">{{ on ? t('sample.onNote') : t('sample.intro') }}</p>
    <p v-if="message" class="banner" :class="{ bad: message.bad }" role="status">{{ message.text }}</p>
    <div class="acts">
      <template v-if="on">
        <RouterLink class="btn pri" :to="{ name: 'today' }">{{ t('sample.openToday') }}</RouterLink>
        <button class="btn" type="button" :disabled="!!busy" @click="remove">{{ busy === 'remove' ? t('sample.removing') : t('sample.remove') }}</button>
      </template>
      <button v-else class="btn pri" type="button" :disabled="!!busy" @click="start">{{ busy === 'start' ? t('sample.starting') : t('sample.start') }}</button>
    </div>
  </section>
</template>

<style scoped>
.sample-card { display: flex; flex-direction: column; gap: 10px; border-style: dashed; border-color: var(--accent-line); }
.head { display: flex; align-items: center; gap: 8px; }
.head .ch { margin: 0; }
.s { margin: 0; }
.banner { margin: 0; }
.acts { display: flex; flex-wrap: wrap; gap: 8px; }
</style>
