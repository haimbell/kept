/// <reference types="vitest/config" />
import { defineConfig } from 'vite'
import vue from '@vitejs/plugin-vue'

export default defineConfig({
  plugins: [vue()],
  server: {
    // `dotnet run --project src/Kept.Api` listens on 5080 (launchSettings).
    proxy: { '/api': 'http://localhost:5080', '/health': 'http://localhost:5080' },
  },
  test: {
    projects: [
      // Markup tests render to HTML on node (test/render.ts).
      { extends: true, test: { name: 'unit', environment: 'node', exclude: ['**/node_modules/**', 'src/**/*.click.test.ts'] } },
      // Click tests mount client-compiled components with a DOM-free renderer (test/mount.ts).
      { extends: true, test: { name: 'click', environment: './src/test/clientEnvironment.ts', include: ['src/**/*.click.test.ts'] } },
    ],
  },
})
