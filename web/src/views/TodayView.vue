<script setup lang="ts">
import { useI18n } from 'vue-i18n'

const { t, d } = useI18n()
</script>

<template>
  <header class="top">
    <h1 class="h1">{{ t('today.title') }}</h1>
    <span class="muted">{{ d(new Date(), { weekday: 'long', day: 'numeric', month: 'long' }) }}</span>
  </header>
  <section class="card empty">{{ t('today.empty') }}</section>
</template>
