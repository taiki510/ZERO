import react from '@vitejs/plugin-react'
import { configDefaults, defineConfig } from 'vitest/config'

// 開発時は Vite の開発サーバーから /api をバックエンド（dotnet run, ポート5080）へ中継する。
// 本番はビルド結果をバックエンドが同じオリジンで配信するので、中継は使わない。
export default defineConfig({
  plugins: [react()],
  server: {
    proxy: {
      '/api': 'http://localhost:5080',
    },
  },
  test: {
    environment: 'jsdom',
    setupFiles: ['./src/test-setup.ts'],
    // 混んだ環境で1件が5秒の既定を超えて落ちるのを避ける（#418）。
    testTimeout: 15000,
    // e2e/ の *.e2e.ts は Playwright の試験（playwright.config.ts の testMatch と同じ）。vitest では動かさない。
    exclude: [...configDefaults.exclude, 'e2e/**/*.e2e.ts'],
  },
})
