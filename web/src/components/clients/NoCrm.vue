<script setup lang="ts">
import { useI18n } from 'vue-i18n'

/** Clients before a CRM is connected: the list fills itself once one is, and tiers are optional. A link, not a step. */
const { t } = useI18n()
</script>

<template>
  <section class="card empty-crm">
    <p class="ch">{{ t('clients.title') }}</p>
    <h2 class="h2">{{ t('clients.empty.title') }}</h2>
    <p class="s">{{ t('clients.empty.body') }}</p>
    <RouterLink class="btn lg cta" :to="{ name: 'settings-connector-apps' }">{{ t('clients.empty.cta') }}</RouterLink>
    <p class="s">{{ t('clients.empty.tiers') }}</p>
    <p class="s">{{ t('clients.empty.meanwhile') }}</p>
  </section>
</template>

<style scoped>
.h2 { margin: 0; font-size: 18px; }
.empty-crm { display: flex; flex-direction: column; align-items: flex-start; gap: 10px; padding: 28px; margin-block-end: 16px; background: var(--deadline-bg); border-color: var(--focus); }
.empty-crm .ch { margin: 0; color: var(--due-ink); }
.empty-crm .s { margin: 0; max-inline-size: 560px; }
.cta { background: var(--accent); border-color: var(--accent); color: #fff; text-decoration: none; display: inline-flex; align-items: center; }
.cta:hover { background: var(--link-hover); border-color: var(--link-hover); color: #fff; }
</style>
