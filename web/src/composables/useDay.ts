import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import { planApi, type DayView } from '../api/plan'
import { currentUser } from '../session'
import { todayIn } from '../lib/time'

/** The day in ?date= (today by default) from /api/day, plus a ticking "now" for the now line. */
export function useDay() {
  const route = useRoute()
  const zone = computed(() => currentUser.value?.timeZone ?? Intl.DateTimeFormat().resolvedOptions().timeZone)
  const date = computed(() => (typeof route.query.date === 'string' ? route.query.date : todayIn(zone.value)))
  const day = ref<DayView | null>(null)
  const failed = ref(false)
  const now = ref(new Date().toISOString())

  async function load() {
    try {
      day.value = await planApi.day(date.value)
      failed.value = false
    } catch {
      failed.value = true
    }
  }

  let timer: ReturnType<typeof setInterval> | undefined
  onMounted(() => {
    void load()
    timer = setInterval(() => (now.value = new Date().toISOString()), 60_000)
  })
  onBeforeUnmount(() => clearInterval(timer))
  watch(date, load)

  const isToday = computed(() => date.value === todayIn(zone.value))
  return { date, day, failed, load, now: computed(() => (isToday.value ? now.value : null)), isToday }
}
