/** A drawn block's vertical extent on the calendar, in pixels from the top. */
export interface Box {
  top: number
  bottom: number
}

/** Where a block sits across: column `col` (0-based) of `cols` equal columns. */
export interface Column {
  col: number
  cols: number
}

/** Below this many pixels a block's text isn't legible, so it's drawn this tall (a 15-minute block at 64px an hour is 14px). */
export const MIN_BLOCK_PX = 20
/** A free slot shorter than this keeps its dashed box but not its label (still in the tooltip and for screen readers). */
export const FREE_LABEL_PX = 22
/** A free slot squeezed below this by the blocks around it isn't drawn. */
export const FREE_MIN_PX = 10
/** Below this height a block is one line: its title and at most one key chip. */
export const ONELINE_PX = 44
/** A day column narrower than this (a phone's week) stacks short back-to-back blocks instead of putting them side by side. */
export const NARROW_PX = 180

/** A block as drawn (`bottom`, at least MIN_BLOCK_PX below its top) and where its time ends (`end`), in pixels. */
export interface Drawn extends Box {
  end: number
}

/**
 * Lays out blocks that overlap on screen side by side, like a calendar app: each group of blocks that overlap one
 * another (directly or through a chain) shares equal columns, and each block takes the first column that is free at
 * its top. Blocks that only touch (one ends where the next starts) don't overlap. Returns one Column per box, in the
 * order given.
 */
export function columns(boxes: Box[]): Column[] {
  const out: Column[] = boxes.map(() => ({ col: 0, cols: 1 }))
  const order = boxes.map((_, i) => i).sort((a, b) => boxes[a]!.top - boxes[b]!.top || boxes[a]!.bottom - boxes[b]!.bottom)
  let group: number[] = []
  let ends: number[] = []
  let groupBottom = -Infinity

  const close = () => {
    for (const i of group) out[i]!.cols = ends.length
    group = []
    ends = []
  }

  for (const i of order) {
    const box = boxes[i]!
    if (box.top >= groupBottom) close()
    let col = ends.findIndex((end) => end <= box.top)
    if (col < 0) {
      col = ends.length
      ends.push(box.bottom)
    } else {
      ends[col] = box.bottom
    }
    out[i]!.col = col
    group.push(i)
    groupBottom = group.length === 1 ? box.bottom : Math.max(groupBottom, box.bottom)
  }
  close()
  return out
}

/**
 * For a narrow column: a block drawn taller than its time stops where the next block starts, so short back-to-back
 * blocks sit one under the other at full width instead of overlapping on screen and going side by side. Blocks that
 * overlap in time keep their height (and still share columns). Returns one Box per block, in the order given.
 */
export function stack(boxes: Drawn[]): Box[] {
  return boxes.map((box) => {
    const next = Math.min(...boxes.filter((b) => b.top >= box.end).map((b) => b.top))
    return next < box.bottom ? { top: box.top, bottom: Math.max(box.end, next - 2) } : { top: box.top, bottom: box.bottom }
  })
}
