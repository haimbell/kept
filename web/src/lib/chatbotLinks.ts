import type { ConnectedClient } from '../api/mcp'

/**
 * Buttons that add Kept to a chatbot. claude.ai (and so the Claude desktop and mobile apps, which share its connectors)
 * has no install link, so its button opens the connector settings with the address copied. Cursor and VS Code take
 * an install link that carries the address, so theirs is one click plus the sign-in.
 */
export const claudeConnectorsUrl = 'https://claude.ai/settings/connectors'

/** The name the chatbot shows for Kept's MCP server. */
const serverName = 'kept'

export function cursorInstallLink(mcpUrl: string): string {
  const config = btoa(JSON.stringify({ url: mcpUrl }))
  return `cursor://anysphere.cursor-deeplink/mcp/install?name=${serverName}&config=${encodeURIComponent(config)}`
}

export function vscodeInstallLink(mcpUrl: string): string {
  return `vscode:mcp/install?${encodeURIComponent(JSON.stringify({ name: serverName, type: 'http', url: mcpUrl }))}`
}

export function claudeCodeCommand(mcpUrl: string): string {
  return `claude mcp add --transport http ${serverName} ${mcpUrl}`
}

/** claude.ai reaches Kept from Anthropic's servers, so it needs a public https address: not localhost or a LAN name. */
export function reachableFromClaudeAi(mcpUrl: string): boolean {
  let u: URL
  try {
    u = new URL(mcpUrl)
  } catch {
    return false
  }
  const host = u.hostname
  if (u.protocol !== 'https:') return false
  if (host === 'localhost' || host.endsWith('.localhost') || host.endsWith('.local') || !host.includes('.')) return false
  return !/^(127\.|10\.|192\.168\.|172\.(1[6-9]|2\d|3[01])\.|\[)/.test(host)
}

/** The chatbot that signed in since `before` (the client ids seen when a button was clicked), if any. */
export function newClient(before: ReadonlySet<string>, now: readonly ConnectedClient[]): ConnectedClient | null {
  return now.find((c) => !before.has(c.id)) ?? null
}
