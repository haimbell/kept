import type { Environment } from 'vitest/runtime'

/**
 * Node, but with components compiled for the client (render functions, not SSR string renderers), so ./mount can
 * mount them with its DOM-free renderer. vite.config.ts runs *.click.test.ts files in it.
 */
export default <Environment>{
  name: 'client-node',
  viteEnvironment: 'client',
  setup: () => ({ teardown: () => {} }),
}
