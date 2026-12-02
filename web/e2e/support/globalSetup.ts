// 通し試験の前に、コンテナの中の 127.0.0.1:8080 からアプリへの中継を始める（理由は forward.ts）。
import { startForward } from './forward.ts'

export default async function globalSetup(): Promise<() => Promise<void>> {
  const server = await startForward()
  return () => new Promise<void>((resolve) => server.close(() => resolve()))
}
