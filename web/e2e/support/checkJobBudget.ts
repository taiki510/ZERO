// CI の通し試験を流すジョブの最後に流す（ci.yml の e2e、screen-album.yml の build）。ジョブの始まりからの時間（日付の変わり目の
// 待ちの時間帯を除く）が上限を超えたら失敗にする（#1135。理由は caseClock.ts の JOB_BUDGET_WITHOUT_WAIT_SECONDS）。
// ZERO_JOB_STARTED_AT（ジョブの最初の手順が記録する UNIX 秒）が読めないときは、確かめずに通さず、失敗にする。
import { JOB_BUDGET_WITHOUT_WAIT_SECONDS, secondsWithoutWait } from './caseClock.ts'

const raw = process.env.ZERO_JOB_STARTED_AT ?? ''
const startedMs = /^[0-9]+$/.test(raw) ? Number(raw) * 1000 : Number.NaN
const now = Date.now()
// 0 時間より前や、GitHub のホストランナーのジョブの上限（6時間）より前の値は、記録の誤り
if (!(startedMs <= now && now - startedMs <= 6 * 3600 * 1000)) {
  console.error(`::error::ジョブの始まりの時刻（ZERO_JOB_STARTED_AT）が読めません：「${raw}」`)
  process.exit(1)
}
const used = secondsWithoutWait(new Date(startedMs), new Date(now))
const text = (s: number): string => `${Math.floor(s / 60)}分${s % 60}秒`
console.log(`待ちを除いたジョブの時間：${text(used)}（上限 ${text(JOB_BUDGET_WITHOUT_WAIT_SECONDS)}）`)
if (used > JOB_BUDGET_WITHOUT_WAIT_SECONDS) {
  console.error(
    '::error::通し試験を流すジョブが上限を超えました。このままだと、日付の変わり目の待ちが入る実行が打ち切られます。' +
      '通し試験の組を増やしてください（通し試験は scripts/ci-e2e-tests.sh、撮影集は screen-album.yml。上限の決め方は web/e2e/support/caseClock.ts）。',
  )
  process.exit(1)
}
