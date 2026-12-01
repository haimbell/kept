<script setup lang="ts">
import { computed, ref, useId } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { authApi, isAdmin, isManager } from '../api/auth'
import { useMenuButton } from '../composables/useMenuButton'
import { desktopOffer } from '../lib/desktop'
import { settingsSections } from '../lib/settingsMenu'
import { currentUser, signedOut } from '../session'

/**
 * The avatar's profile menu (design: D · Today only): who you are, then My settings (hours, constants, connections,
 * chatbot, notifications, language), Admin for admins, then Get the desktop app (Mac and Windows browsers only), Change
 * password and Sign out. A menu button: Enter, Space or ↓ opens it on the first item,
 * ↑ on the last; ↑ ↓ Home End move, Escape closes and returns to the button, Tab or a click outside just closes.
 */
const { t } = useI18n()
const router = useRouter()
const route = useRoute()
const { open, button, menu, hide, toggle, onButtonKey, onMenuKey } = useMenuButton()
const id = `profile-${useId()}`

const sections = computed(() => settingsSections(currentUser.value))
const offerApp = ref(false)
void desktopOffer().then((o) => (offerApp.value = o !== null))
// "Admin · Support": the person's role, then their first team (or the organisation).
const who = computed(() => {
  const user = currentUser.value
  if (!user) return ''
  const role = isAdmin(user) ? t('nav.admin') : isManager(user) ? t('nav.manager') : user.jobRole
  return [role, user.teams[0]?.name ?? user.org.name].filter(Boolean).join(' · ')
})
// The avatar's initials: first letters of the first two words, in any script.
const initials = computed(() =>
  (currentUser.value?.displayName ?? '')
    .split(/\s+/)
    .filter(Boolean)
    .slice(0, 2)
    .map((w) => w.charAt(0).toUpperCase())
    .join(''),
)

async function signOut() {
  hide()
  await authApi.logout()
  signedOut()
  await router.push({ name: 'login' })
}
</script>

<template>
  <div class="pm">
    <button ref="button" class="avatar" type="button" :aria-label="t('nav.account')" aria-haspopup="menu" :aria-expanded="open" :aria-controls="`${id}-menu`"
      @click="toggle" @keydown="onButtonKey">
      <span aria-hidden="true">{{ initials }}</span>
    </button>
    <div v-show="open" ref="menu" class="pop" @keydown="onMenuKey">
      <div class="head">
        <span class="name">{{ currentUser?.displayName }}</span>
        <span class="sub">{{ who }}</span>
      </div>
      <div :id="`${id}-menu`" role="menu" :aria-label="t('nav.account')">
        <div role="group" :aria-labelledby="`${id}-mine`">
          <span :id="`${id}-mine`" class="gh" role="presentation">{{ t('settings.mineTitle') }}</span>
          <RouterLink v-for="s in sections.mine" :key="s.name" class="mi" role="menuitem" tabindex="-1" :to="{ name: s.name }" @click="hide()">{{ t(s.label) }}</RouterLink>
        </div>
        <div v-if="sections.admin.length" role="group" class="admin" :aria-labelledby="`${id}-admin`">
          <span :id="`${id}-admin`" class="gh" role="presentation">{{ t('settings.adminTitle') }}</span>
          <RouterLink v-for="s in sections.admin" :key="s.name" class="mi" role="menuitem" tabindex="-1" :to="{ name: s.name }" @click="hide()">{{ t(s.label) }}</RouterLink>
        </div>
        <div role="separator" class="sep"></div>
        <RouterLink v-if="offerApp" class="mi" role="menuitem" tabindex="-1" :to="{ name: 'settings-notifications', hash: '#desktop' }" @click="hide()">{{ t('desktopApp.menu') }}</RouterLink>
        <!-- Back here after saving or cancelling. -->
        <RouterLink class="mi" role="menuitem" tabindex="-1" :to="{ name: 'password', query: { next: route.fullPath } }" @click="hide()">{{ t('nav.changePassword') }}</RouterLink>
        <button class="mi out" type="button" role="menuitem" tabindex="-1" @click="signOut">{{ t('nav.signOut') }}</button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.pm { position: relative; }
.pop {
  position: absolute; inset-block-start: calc(100% + 12px); inset-inline-end: 0; z-index: 60; inline-size: 280px; max-inline-size: calc(100vw - 24px);
  max-block-size: calc(100dvh - 88px); overflow-y: auto; box-sizing: border-box; padding: 8px;
  background: var(--surface); border: 1px solid var(--line); border-radius: var(--radius); box-shadow: 0 12px 32px rgba(16, 24, 40, 0.16); color: var(--ink);
}
.head { display: flex; flex-direction: column; gap: 2px; padding: 10px 12px 12px; margin-block-end: 6px; border-block-end: 1px solid var(--line); }
.name { font-weight: 600; }
.sub { color: var(--muted); font-size: 13px; }
.gh { display: block; padding: 6px 12px 2px; color: var(--muted); font-size: 12px; font-weight: 600; }
.admin { margin-block-start: 6px; padding-block-start: 4px; border-block-start: 1px solid var(--line); }
.mi {
  display: flex; align-items: center; inline-size: 100%; min-block-size: 40px; box-sizing: border-box; padding-inline: 12px; border: 0; border-radius: var(--radius-sm);
  background: transparent; color: var(--ink-2); font: inherit; font-weight: 500; text-decoration: none; text-align: start; cursor: pointer;
}
.mi:hover, .mi:focus-visible { background: var(--hover); color: var(--ink); outline: none; }
.mi:focus-visible { box-shadow: inset 0 0 0 2px var(--accent); }
.mi.router-link-active { color: var(--accent-ink); font-weight: 600; }
.sep { block-size: 1px; margin-block: 6px; background: var(--line); }
.out { color: var(--muted); }
</style>
