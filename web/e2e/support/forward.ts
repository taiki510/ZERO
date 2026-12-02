// ブラウザのコンテナの中の 127.0.0.1:8080 を、同じプロジェクトのアプリ（app:8080）へ中継する（#165）。
//
// なぜ中継するか：ブラウザに http://app:8080/ を直接開かせると、Chromium は localhost 以外の http を https に上げようとして
// 開けない。また、localhost 以外の http は「安全な文脈」でないので、ホストのブラウザで http://127.0.0.1:<ポート>/ を開いたときと
// 振る舞いが変わる（Cookie・ブラウザの API）。中継すれば、ブラウザからは利用者と同じく 127.0.0.1 のアプリに見える。
import { createConnection, createServer, type Server } from 'node:net'

export const localAppUrl = 'http://127.0.0.1:8080/'

export async function startForward(): Promise<Server> {
  const upstream = process.env.ZERO_APP_UPSTREAM ?? 'app:8080'
  const m = /^([a-z0-9.-]+):(\d+)$/.exec(upstream)
  if (m === null) throw new Error(`ZERO_APP_UPSTREAM の形が違います: ${upstream}`)
  const host = m[1] as string
  const port = Number(m[2])
  const server = createServer((client) => {
    const target = createConnection({ host, port })
    client.pipe(target)
    target.pipe(client)
    client.on('error', () => target.destroy())
    target.on('error', () => client.destroy())
  })
  await new Promise<void>((resolve, reject) => {
    server.once('error', reject)
    server.listen(8080, '127.0.0.1', () => resolve())
  })
  server.unref()
  return server
}
