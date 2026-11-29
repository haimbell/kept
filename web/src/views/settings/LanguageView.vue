<script setup lang="ts">
import { onMounted } from 'vue'
import { useI18n } from 'vue-i18n'
import { useMyWeek } from '../../composables/useMyWeek'
import { locales } from '../../i18n'

/**
 * Language (design: D · Today only, My settings): the language Kept speaks to you in, here and in what it sends
 * (Hebrew mirrors the layout). Picking one saves it and switches at once.
 */
const { t } = useI18n()
const week = useMyWeek()
onMounted(week.load)

async function pick(code: string) {
  if (week.form.language === code || week.saving.value) return
  const before = week.form.language
  week.form.language = code
  if (!(await week.save())) week.form.language = before
}
</script>

<template>
  <p v-if="week.failed.value" class="card error" role="alert">{{ t('settings.loadFailed') }} <button class="link" type="button" @click="week.load">{{ t('common.retry') }}</button></p>
  <p v-else-if="!week.loaded.value" class="muted">{{ t('common.loading') }}</p>
  <section v-else class="card mine" aria-labelledby="language-h">
    <div>
      <h2 id="language-h" class="h2">{{ t('settings.language') }}</h2>
      <p class="s">{{ t('settings.languageLead') }}</p>
    </div>
    <div class="pills" role="radiogroup" aria-labelledby="language-h">
      <label v-for="l in locales" :key="l.code" class="pill" :class="{ on: week.form.language === l.code }" :lang="l.code">
        <input type="radio" name="language" :value="l.code" :checked="week.form.language === l.code" :disabled="week.saving.value" @change="pick(l.code)" />{{ l.name }}
      </label>
    </div>
    <span v-if="week.saved.value" class="s ok" role="status">{{ t('settings.saved') }}</span>
    <span v-if="week.saveFailed.value || week.errors.value.language" class="s error" role="alert">{{ week.errors.value.language?.[0] ?? t('settings.saveFailed') }}</span>
  </section>
</template>

<style scoped>
.mine { max-inline-size: 720px; padding: 24px; display: flex; flex-direction: column; gap: 18px; }
.h2 { margin: 0; font-size: 18px; }
.mine .s { margin: 4px 0 0; }
.pill { background: var(--surface); }
.ok { color: var(--ok-ink); }
</style>
