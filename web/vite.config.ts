import react from '@vitejs/plugin-react'
import { defineConfig } from 'vitest/config'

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
  },
})
