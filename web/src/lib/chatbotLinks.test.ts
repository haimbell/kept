import { describe, expect, it } from 'vitest'
import type { ConnectedClient } from '../api/mcp'
import { claudeCodeCommand, cursorInstallLink, newClient, reachableFromClaudeAi, vscodeInstallLink } from './chatbotLinks'

const mcp = 'https://kept.example.com/mcp'

describe('install links', () => {
  it('gives Cursor the address as base64 JSON config', () => {
    const link = new URL(cursorInstallLink(mcp))
    expect(link.protocol).toBe('cursor:')
    expect(link.searchParams.get('name')).toBe('kept')
    expect(JSON.parse(atob(link.searchParams.get('config')!))).toEqual({ url: mcp })
  })

  it('gives VS Code an http server named kept', () => {
    const link = vscodeInstallLink(mcp)
    expect(link.startsWith('vscode:mcp/install?')).toBe(true)
    expect(JSON.parse(decodeURIComponent(link.slice('vscode:mcp/install?'.length)))).toEqual({ name: 'kept', type: 'http', url: mcp })
  })

  it('builds the Claude Code command', () => {
    expect(claudeCodeCommand(mcp)).toBe('claude mcp add --transport http kept https://kept.example.com/mcp')
  })
})

describe('reachableFromClaudeAi', () => {
  it('accepts a public https address', () => {
    expect(reachableFromClaudeAi(mcp)).toBe(true)
    expect(reachableFromClaudeAi('https://abc.trycloudflare.com/mcp')).toBe(true)
  })

  it('rejects http, localhost, LAN names and private addresses', () => {
    for (const u of ['http://kept.example.com/mcp', 'https://localhost:8080/mcp', 'https://kept.local/mcp', 'https://kept/mcp',
      'https://127.0.0.1/mcp', 'https://192.168.1.5/mcp', 'https://10.0.0.2/mcp', 'https://172.20.0.1/mcp', 'not a url']) {
      expect(reachableFromClaudeAi(u), u).toBe(false)
    }
  })
})

describe('newClient', () => {
  const client = (id: string): ConnectedClient => ({ id, name: `Client ${id}`, scopes: ['plan:read'], createdAt: '2026-11-30T09:00:00Z', lastUsedAt: null })

  it('finds the chatbot that signed in after the click', () => {
    expect(newClient(new Set(['a']), [client('a'), client('b')])?.id).toBe('b')
  })

  it('is null while nothing new has signed in', () => {
    expect(newClient(new Set(['a']), [client('a')])).toBeNull()
    expect(newClient(new Set(), [])).toBeNull()
  })
})
