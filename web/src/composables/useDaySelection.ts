import { computed, type Ref } from 'vue'
import { useRoute, useRouter, type LocationQuery } from 'vue-router'
import type { CalendarItem } from '../lib/planCalendar'

/**
 * Which item on the day has its panel open, kept in the URL so it is linkable: ?task=<id> for a task's block (the
 * task panel), ?item=<key> for anything else on the calendar (a constant, a free slot, a meeting, recurring work, a
 * shoulder). Week mode links into Today with the same query.
 */
export function selectionQuery(item: CalendarItem): { task: string } | { item: string } {
  return item.source.type === 'block' && item.source.block.task ? { task: item.source.block.task.id } : { item: item.key }
}

function without(query: LocationQuery) {
  const rest = { ...query }
  delete rest.task
  delete rest.item
  delete rest.from
  return rest
}

export function useDaySelection(items: Ref<CalendarItem[]>) {
  const route = useRoute()
  const router = useRouter()
  const selectedTask = computed(() => (typeof route.query.task === 'string' ? route.query.task : null))
  const selectedItem = computed(() => {
    const key = typeof route.query.item === 'string' ? route.query.item : null
    return key ? items.value.find((i) => i.key === key) ?? null : null
  })
  const selectedKey = computed(() =>
    selectedTask.value
      ? items.value.find((i) => i.source.type === 'block' && i.source.block.task?.id === selectedTask.value)?.key ?? null
      : selectedItem.value?.key ?? null,
  )
  function select(item: CalendarItem) {
    void router.replace({ query: { ...without(route.query), ...selectionQuery(item) } })
  }
  function close() {
    void router.replace({ query: without(route.query) })
  }
  return { selectedTask, selectedItem, selectedKey, select, close }
}
