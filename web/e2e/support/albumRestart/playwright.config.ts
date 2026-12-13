// 撮影集の番号の試験（../albumRestart.test.ts）だけが使う、Playwright の小さな設定（#665 のレビューの必須1）。
// 本物の通し試験（web/playwright.config.ts）と同じく、1つずつ順に流し、流し直さない。ブラウザは使わない。
import { defineConfig } from '@playwright/test'

export default defineConfig({
  testDir: '.',
  testMatch: '*.album-fixture.ts',
  outputDir: `${process.env.ZERO_ALBUM_DIR ?? '/nonexistent'}/test-results`,
  workers: 1,
  fullyParallel: false,
  retries: 0,
  reporter: [['line']],
})
