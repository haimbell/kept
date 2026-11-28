<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { api, type Task } from '../api'
import { effortChoices, formatEffort } from '../effort'

const { t, d, locale } = useI18n()

const mine = ref<Task[]>([])
const upForGrabs = ref<Task[]>([])
const loaded = ref(false)
const failed = ref(false)
const title = ref('')
const effort = ref(900)
const busy = ref(false)

// Done items stay in place, struck through, until the next load, so a mis-tap is one tap to undo.
const openCount = computed(() => mine.value.filter((x) => x.status === 'open').length)

async function load() {
  try {
    ;[mine.value, upForGrabs.value] = await Promise.all([api.tasks('mine'), api.tasks('unassigned')])
    failed.value = false
  } catch {
    failed.value = true
  } finally {
    loaded.value = true
  }
}

async function add() {
  if (!title.value.trim()) return
  busy.value = true
  try {
    mine.value.unshift(await api.createTask({ title: title.value, effortSeconds: effort.value }))
    title.value = ''
  } catch {
    failed.value = true
  } finally {
    busy.value = false
  }
}

async function toggle(task: Task) {
  const updated = await api.setTaskStatus(task.id, task.status === 'done' ? 'open' : 'done')
  mine.value = mine.value.map((x) => (x.id === task.id ? updated : x))
}

async function claim(task: Task) {
  try {
    mine.value.push(await api.claimTask(task.id))
  } finally {
    // Claimed by us or someone faster: either way it is no longer up for grabs.
    upForGrabs.value = upForGrabs.value.filter((x) => x.id !== task.id)
  }
}

onMounted(load)
</script>

<template>
  <header class="top">
    <h1 class="h1">{{ t('today.title') }}</h1>
    <span class="muted">{{ d(new Date(), { weekday: 'long', day: 'numeric', month: 'long' }) }}</span>
  </header>

  <form class="card quick-add" @submit.prevent="add">
    <input v-model="title" :placeholder="t('today.addPlaceholder')" :aria-label="t('today.addPlaceholder')" maxlength="300" />
    <select v-model="effort" :aria-label="t('today.effort')">
      <option v-for="s in effortChoices" :key="s" :value="s">{{ formatEffort(s, locale) }}</option>
    </select>
    <button class="btn pri" type="submit" :disabled="busy || !title.trim()">{{ t('today.add') }}</button>
  </form>

  <p v-if="failed" class="error" role="alert">{{ t('errors.generic') }}</p>

  <section v-if="loaded" class="card list">
    <div v-if="mine.length === 0" class="empty">{{ t('today.empty') }}</div>
    <div v-else class="list-head muted">{{ t('today.open', { n: openCount }) }}</div>
    <div v-for="task in mine" :key="task.id" class="task" :class="{ done: task.status === 'done', high: task.priority >= 8 }">
      <input type="checkbox" :checked="task.status === 'done'" :aria-label="t('today.markDone', { title: task.title })" @change="toggle(task)" />
      <span class="task-title">{{ task.title }}</span>
      <span v-for="tag in task.tags" :key="tag" class="chip">{{ tag }}</span>
      <a v-if="task.sourceUrl" class="chip" :href="task.sourceUrl" target="_blank" rel="noopener noreferrer">{{ t('today.source') }}</a>
      <span class="muted effort">{{ formatEffort(task.effortSeconds, locale) }}</span>
    </div>
  </section>

  <section v-if="upForGrabs.length" class="card list">
    <div class="list-head"><strong>{{ t('today.upForGrabs') }}</strong> <span class="muted">{{ t('today.upForGrabsHint') }}</span></div>
    <div v-for="task in upForGrabs" :key="task.id" class="task" :class="{ high: task.priority >= 8 }">
      <span class="task-title">{{ task.title }}</span>
      <span class="muted effort">{{ formatEffort(task.effortSeconds, locale) }}</span>
      <button class="btn" type="button" @click="claim(task)">{{ t('today.claim') }}</button>
    </div>
  </section>
</template>
