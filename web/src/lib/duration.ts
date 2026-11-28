const DAY = /^(days|day|d)$/
const HOUR = /^(hours|hour|hrs|hr|h|שעות|שעה|ש)$/

/**
 * Reads an estimate as people type it: "4 h", "1h30", "1.5 h", "45 min", "45" (minutes), "2d" (working days of
 * 8 h), and the Hebrew "3 ש׳" / "20 דק׳". Returns seconds, or null when it can't tell.
 */
export function parseEffort(text: string): number | null {
  const s = text.trim().toLowerCase().replace(',', '.')
  if (/^\d+(\.\d+)?$/.test(s)) {
    const minutes = parseFloat(s)
    return minutes > 0 ? Math.round(minutes * 60) : null
  }
  const token = /(\d+(?:\.\d+)?)\s*(days|day|d|hours|hour|hrs|hr|h|minutes|minute|mins|min|m|שעות|שעה|ש|דקות|דקה|דק|ד)?[׳'.]?\s*/y
  let total = 0
  let at = 0
  while (at < s.length) {
    token.lastIndex = at
    const m = token.exec(s)
    if (!m || m[0].length === 0) return null
    const value = parseFloat(m[1]!)
    const unit = m[2] ?? 'm'
    total += DAY.test(unit) ? value * 8 * 3600 : HOUR.test(unit) ? value * 3600 : value * 60
    at = token.lastIndex
  }
  return total > 0 ? Math.round(total) : null
}
