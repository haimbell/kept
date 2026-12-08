/// <reference types="vitest/config" />
import { defineConfig, type Plugin } from 'vite'
import vue from '@vitejs/plugin-vue'

/**
 * `vite --mode mock` (npm run dev:mock): /api is answered from src/mock, signed in as a sample admin, with no API, database
 * or login. For looking at screens with realistic data and for scripts/ui-check.mjs.
 */
// The bits of Node's request and response the mock uses (this config is type-checked without Node's types).
type MockRequest = { method?: string; url?: string; headers?: { cookie?: string }; on(event: 'data' | 'end', listener: (chunk: Uint8Array) => void): void }
type MockResponse = { writeHead(status: number, headers: Record<string, string>): void; end(body?: string): void }

function mockApi(): Plugin {
  return {
    name: 'kept-mock-api',
    configureServer(server) {
      const handle = async (req: MockRequest, res: MockResponse) => {
        const raw = await new Promise<string>((done) => {
          const text = new TextDecoder()
          let body = ''
          req.on('data', (c: Uint8Array) => (body += text.decode(c, { stream: true })))
          req.on('end', () => done(body + text.decode()))
        })
        const { answer } = (await server.ssrLoadModule('/src/mock/api.ts')) as typeof import('./src/mock/api')
        const found = answer(req.method ?? 'GET', `/api${req.url ?? ''}`, raw ? JSON.parse(raw) : undefined, req.headers?.cookie ?? '')
        if (!found) {
          server.config.logger.warn(`[mock] no answer for ${req.method} /api${req.url}`)
          res.writeHead(501, { 'Content-Type': 'application/json', 'X-Kept-Mock': 'missing' })
          res.end(JSON.stringify({ title: `No mock for ${req.method} /api${req.url}` }))
          return
        }
        res.writeHead(found.status, found.body === undefined ? {} : { 'Content-Type': 'application/json' })
        res.end(found.body === undefined ? undefined : JSON.stringify(found.body))
      }
      server.middlewares.use('/api', handle as never)
    },
  }
}

export default defineConfig(({ mode }) => ({
  plugins: mode === 'mock' ? [vue(), mockApi()] : [vue()],
  server: {
    // `dotnet run --project src/Kept.Api` listens on 5080 (launchSettings).
    proxy: mode === 'mock' ? undefined : { '/api': 'http://localhost:5080', '/health': 'http://localhost:5080' },
  },
  test: {
    projects: [
      // Markup tests render to HTML on node (test/render.ts).
      { extends: true, test: { name: 'unit', environment: 'node', exclude: ['**/node_modules/**', 'src/**/*.click.test.ts'] } },
      // Click tests mount client-compiled components with a DOM-free renderer (test/mount.ts).
      { extends: true, test: { name: 'click', environment: './src/test/clientEnvironment.ts', include: ['src/**/*.click.test.ts'] } },
    ],
  },
}))
