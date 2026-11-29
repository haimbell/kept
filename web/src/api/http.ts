/** The one fetch wrapper. Feature modules in this folder build on it; add a file per feature. */
export class ApiError extends Error {
  constructor(
    readonly status: number,
    readonly fieldErrors: Record<string, string[]> = {},
    /** The JSON answer, for errors that say more than field errors (a 409's { overlaps }). */
    readonly body: unknown = undefined,
  ) {
    super(`API ${status}`)
  }
}

export async function request<T>(method: string, path: string, body?: unknown): Promise<T> {
  const response = await fetch(path, {
    method,
    credentials: 'same-origin',
    headers: body === undefined ? {} : { 'Content-Type': 'application/json' },
    body: body === undefined ? undefined : JSON.stringify(body),
  })
  if (!response.ok) {
    const problem = response.headers.get('content-type')?.includes('json') ? await response.json() : {}
    throw new ApiError(response.status, problem.errors ?? {}, problem)
  }
  return response.status === 204 ? (undefined as T) : ((await response.json()) as T)
}

/** Builds "?a=1&b=2" from the defined values only. */
export function query(params: Record<string, string | number | boolean | null | undefined>): string {
  const entries = Object.entries(params).filter(([, v]) => v !== undefined && v !== null) as [string, string | number | boolean][]
  return entries.length ? `?${new URLSearchParams(entries.map(([k, v]) => [k, String(v)]))}` : ''
}
