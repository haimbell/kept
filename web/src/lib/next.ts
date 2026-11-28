/**
 * Where to go after sign-in, from `?next=`: a local path only ("/api/oauth/authorize?…", "/week"), never another
 * site ("//evil.example", "https://…", "/\\evil.example") and nothing that isn't a plain path.
 */
export function safeNext(value: unknown): string | null {
  const next = Array.isArray(value) ? value[0] : value
  if (typeof next !== 'string' || next.length === 0 || next.length > 2048) return null
  if (!next.startsWith('/') || next.startsWith('//') || next.startsWith('/\\')) return null
  // eslint-disable-next-line no-control-regex
  if (/[\u0000-\u001f\\]/.test(next)) return null
  try {
    const base = 'https://kept.invalid'
    const url = new URL(next, base)
    if (url.origin !== base) return null
    return url.pathname + url.search + url.hash
  } catch {
    return null
  }
}

/** Server routes (the MCP OAuth consent flow) need a full page load; app routes use the router. */
export function isServerPath(path: string): boolean {
  return path.startsWith('/api/') || path.startsWith('/.well-known/') || path === '/mcp' || path.startsWith('/mcp/')
}
