import { request } from './http'

export type TokenScope = 'plan:read' | 'tasks:write' | 'manager' | 'admin'

export interface McpInfo {
  mcpUrl: string
  /** The scopes this person may grant. */
  scopes: TokenScope[]
  toolCallsLast30Days: number
  responseTokensLast30Days: number
}

export interface AccessToken {
  id: string
  name: string
  prefix: string
  scopes: TokenScope[]
  createdAt: string
  expiresAt: string | null
  lastUsedAt: string | null
}

export interface ConnectedClient {
  id: string
  name: string
  scopes: TokenScope[]
  createdAt: string
  lastUsedAt: string | null
}

/** Connect Claude Code: a command holding a one-time setup code (single use, until expiresAt). */
export interface AgentSetup {
  command: string
  expiresAt: string
}

export const mcpApi = {
  info: () => request<McpInfo>('GET', '/api/mcp/info'),
  tokens: () => request<AccessToken[]>('GET', '/api/mcp/tokens'),
  /** The token itself is in this reply only. */
  createToken: (name: string, scopes: TokenScope[], expiresInDays: number | null) =>
    request<{ info: AccessToken; token: string }>('POST', '/api/mcp/tokens', { name, scopes, expiresInDays }),
  revokeToken: (id: string) => request<void>('DELETE', `/api/mcp/tokens/${id}`),
  clients: () => request<ConnectedClient[]>('GET', '/api/mcp/clients'),
  revokeClient: (id: string) => request<void>('DELETE', `/api/mcp/clients/${id}`),
  agentSetup: () => request<AgentSetup>('POST', '/api/mcp/agent-setup'),
}
