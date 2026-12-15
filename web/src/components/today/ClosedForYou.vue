<script setup lang="ts">
import { ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { closedForYouApi, type ClosedForYou } from '../../api/closedForYou'
import Icon from '../Icon.vue'

/**
 * "Closed for you: N already done in GitHub" (#192), one compact row under My agents' folded row: the tasks Kept closed
 * today because GitHub says the work is finished (a PR merged, an issue closed as completed). Show lists their titles;
 * a title opens the task, and Undo opens it again as it was. Not planned or unmerged work is never here: Kept only
 * suggests that done, and the person decides.
 */
const props = defineProps<{ items: ClosedForYou[]; selectedTaskId?: string | null }>()
const emit = defineEmits<{ open: [taskId: string]; changed: [] }>()
const { t } = useI18n()

const shown = ref(false)
const busy = ref<string | null>(null)
const failed = ref<string | null>(null)

async function undo(item: ClosedForYou) {
  if (busy.value) return
  busy.value = item.id
  failed.value = null
  try {
    await closedForYouApi.undo(item.id)
    emit('changed')
  } catch {
    failed.value = item.id
  } finally {
    busy.value = null
  }
}
</script>

<template>
  <div v-if="props.items.length" class="closed-you">
    <button type="button" class="cy-h" :aria-expanded="shown" aria-controls="closed-you-list" @click="shown = !shown">
      <Icon name="check" class="ic" />
      <span class="cy-sum">{{ t('today.closedForYou.line', props.items.length) }}</span>
      <span class="cy-more">{{ shown ? t('today.closedForYou.hide') : t('today.closedForYou.show') }}</span>
    </button>
    <ul v-if="shown" id="closed-you-list" class="cy-list">
      <li v-for="c in props.items" :key="c.id">
        <button type="button" class="cy-t" :class="{ selected: c.id === props.selectedTaskId }" @click="emit('open', c.id)">
          <span class="t" dir="auto">{{ c.title }}</span>
          <span class="st">{{ t(`today.closedForYou.${c.closedAs}`) }}</span>
        </button>
        <button type="button" class="btn sm" :disabled="busy === c.id" :aria-label="t('today.closedForYou.undoLabel', { title: c.title })" @click="undo(c)">{{ t('today.closedForYou.undo') }}</button>
        <p v-if="failed === c.id" class="err" role="alert">{{ t('today.closedForYou.undoFailed') }}</p>
      </li>
    </ul>
  </div>
</template>

<style scoped>
.closed-you { margin: 0 0 8px; border: 1px solid var(--line); border-radius: 6px; background: var(--surface); }
.cy-h { inline-size: 100%; display: flex; align-items: center; gap: 6px; min-block-size: 28px; padding: 2px 8px; border: 0; border-radius: 6px; background: none; font: inherit; font-size: 12px; color: var(--ink-2); text-align: start; cursor: pointer; }
.cy-h:hover { box-shadow: 0 0 0 3px var(--focus); }
.cy-h .ic { flex: none; inline-size: 14px; block-size: 14px; color: var(--ok-ink); }
.cy-sum { flex: 1 1 auto; min-inline-size: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; font-weight: 500; }
.cy-more { flex: none; color: var(--accent-ink); }
.cy-list { list-style: none; margin: 0; padding: 4px; display: flex; flex-direction: column; gap: 4px; border-block-start: 1px solid var(--line-soft); }
.cy-list li { display: flex; flex-wrap: wrap; align-items: center; gap: 6px; }
.cy-t { flex: 1 1 0; min-inline-size: 0; display: flex; align-items: center; gap: 6px; min-block-size: 28px; padding: 2px 8px; border-radius: 6px; border: 1px solid var(--line-soft); background: var(--surface); font: inherit; font-size: 12px; color: var(--ink-2); text-align: start; cursor: pointer; }
.cy-t:hover, .cy-t.selected { box-shadow: 0 0 0 3px var(--focus); }
.cy-t .t { flex: 1 1 auto; min-inline-size: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; text-decoration: line-through; text-decoration-color: var(--faint); }
.cy-t .st { flex: none; color: var(--faint); }
.cy-list .btn { flex: none; block-size: 28px; font-size: 12px; }
.err { flex-basis: 100%; margin: 0; font-size: 12px; color: var(--danger-ink); }
</style>
