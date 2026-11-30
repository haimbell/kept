/// <reference types="vitest/config" />
import { defineConfig, loadEnv } from 'vite'
import vue from '@vitejs/plugin-vue'

export default defineConfig(({ mode }) => {
  // KEPT_API from the environment (or a .env file); scripts/screenshots.sh points it at its own API.
  const api = loadEnv(mode, '.', 'KEPT_').KEPT_API ?? 'http://localhost:5080'
  return {
    plugins: [vue()],
    server: {
      // `dotnet run --project src/Kept.Api` listens on 5080 (launchSettings).
      proxy: { '/api': api, '/health': api },
    },
    test: {
      projects: [
        // Markup tests render to HTML on node (test/render.ts).
        { extends: true, test: { name: 'unit', environment: 'node', exclude: ['**/node_modules/**', 'src/**/*.click.test.ts'] } },
        // Click tests mount client-compiled components with a DOM-free renderer (test/mount.ts).
        { extends: true, test: { name: 'click', environment: './src/test/clientEnvironment.ts', include: ['src/**/*.click.test.ts'] } },
      ],
    },
  }
})
