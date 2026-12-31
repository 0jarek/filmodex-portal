import react from '@vitejs/plugin-react'
import { defineConfig } from 'vitest/config'
import { pwa } from './pwa/plugin.ts'

export default defineConfig({
  plugins: [react(), pwa()],
  // offline.html to osobna strona „Brak połączenia”, którą przechowuje service worker.
  // Bez łatki dla starych przeglądarek, bo byłaby plikiem wspólnym dla obu stron.
  build: { modulePreload: { polyfill: false }, rolldownOptions: { input: ['index.html', 'offline.html'] } },
  server: { proxy: { '/api': 'http://localhost:5080' } },
  test: { environment: 'happy-dom', testTimeout: 20_000, setupFiles: './src/test-setup.ts' },
})
