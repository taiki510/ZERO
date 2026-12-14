// 部品の見本帳（#664。web/ui-book.html）を、撮影のために静的にビルドする。直接は動かさない。scripts/dev-app.sh ui-book が、ホストで
//   node e2e/album/buildUiBook.ts <出力のフォルダ（リポジトリの外）>
// を動かし、できたものを uiBookShots.ts がブラウザのコンテナの中で撮る。
// 本番のビルド（npm run build。vite.config.ts）とは別の入口で、本番の配布物（dist）には見本帳を入れない。
import react from '@vitejs/plugin-react'
import { resolve } from 'node:path'
import { build } from 'vite'

const out = process.argv[2]
if (out === undefined || !out.startsWith('/')) throw new Error('使い方: buildUiBook.ts <出力のフォルダ（絶対パス）>')
const web = resolve(import.meta.dirname, '../..')
if (resolve(out).startsWith(`${resolve(web, '..')}/`)) throw new Error(`出力のフォルダをリポジトリの中にしません: ${out}`)

await build({
  root: web,
  configFile: false,
  plugins: [react()],
  base: './',
  logLevel: 'warn',
  publicDir: false,
  build: {
    outDir: resolve(out),
    emptyOutDir: true,
    rollupOptions: { input: resolve(web, 'ui-book.html') },
  },
})
console.log(`部品の見本帳をビルドしました: ${out}`)
