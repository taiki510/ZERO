// ブラウザの通し試験（#165）の設定。手元で起動したアプリ（scripts/dev-app.sh up）に向けて、ブラウザのコンテナの中で動かす。
// 直接 npx playwright test と打たない。scripts/dev-app.sh e2e が、開く先（ZERO_APP_URL）と結果の置き場（ZERO_SCREENS_DIR）を渡す。
// 試験のファイルは e2e/*.e2e.ts（vitest の *.test.* と分ける）。
import { defineConfig } from '@playwright/test'

const outDir = process.env.ZERO_SCREENS_DIR ?? '/out'

export default defineConfig({
  testDir: './e2e',
  testMatch: '**/*.e2e.ts',
  globalSetup: './e2e/support/globalSetup.ts',
  outputDir: `${outDir}/test-results`,
  // 架空の利用者は全試験で共有し、同じ利用者の同じ30秒の刻みのコードは2回使えないので、順に流す。
  workers: 1,
  fullyParallel: false,
  forbidOnly: true,
  retries: 0,
  timeout: 120_000,
  reporter: [['list']],
  use: {
    baseURL: process.env.ZERO_APP_URL,
    locale: 'ja-JP',
    timezoneId: 'Asia/Tokyo',
    viewport: { width: 1280, height: 800 },
    screenshot: 'only-on-failure',
    trace: 'retain-on-failure',
  },
  projects: [{ name: 'chromium', use: { browserName: 'chromium' } }],
})
