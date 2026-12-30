// CASE-01 の時刻の扱い（#396）。壁の時計で決まる部分を、時刻を引数に取る関数にまとめ、単体の試験（caseClock.test.ts）で確かめる。
// 時刻は Asia/Tokyo で読む（開発用の医療機関の時間帯。サーバーの serverToday もこの日付）。

// Intl.DateTimeFormat は作るのが重い（1回数十μs〜）ので、1度だけ作って使い回す。試験が1日分（86400回）呼んでも、混んだ状態で時間切れにならない（#439）。
const tokyoClock = new Intl.DateTimeFormat('en-GB', { timeZone: 'Asia/Tokyo', hour: '2-digit', minute: '2-digit', second: '2-digit', hourCycle: 'h23' })

/** Asia/Tokyo の「時:分:秒」を、その日の0時からの秒に。 */
function secondsOfDay(at: Date): number {
  const [h, m, s] = tokyoClock.format(at).split(':')
  return Number(h) * 3600 + Number(m) * 60 + Number(s)
}

/** Asia/Tokyo の「時:分」を、その日の0時からの分に。 */
export function minutesOfDay(at: Date): number {
  return Math.floor(secondsOfDay(at) / 60)
}

const hhmm = (minutes: number): string => `${String(Math.floor(minutes / 60)).padStart(2, '0')}:${String(minutes % 60).padStart(2, '0')}`

/**
 * 日付をまたぐ前に流し始めてよい最後の時刻（23:38。この時刻から後は、日付が変わるまで待つ）。次の3つに収まるように決めた。
 * - 予約を置ける：appointmentTimes が止まるのは読んだ時刻が 23:41 以後のとき。23:37:59 に Date の見出しを読んでから
 *   serverNow を読むまで（ログインと準備。CI で数秒）に約3分の余裕がある。
 * - 日付をまたがない：23:38 前に流し始めれば、試験の持ち時間（5分）が尽きても 23:43 で、CI では約20秒で終わる。
 * - 待ちを抱える外側の持ち時間に収まる：待ちの最長は 23:38:00 から 00:00:30 までの22分30秒。
 *   試験ごとの持ち時間は test.setTimeout(5分＋待ち)＝最長27分30秒、Playwright 全体の持ち時間（globalTimeout）は設けていない。
 *   CI の通し試験を流すジョブ（ci.yml の e2e、screen-album.yml の build）の持ち時間80分に対し、待たないときのジョブ全体の上限
 *   （下の JOB_BUDGET_WITHOUT_WAIT_SECONDS＝50分）と待ちの最長を足して72分30秒で、7分30秒の余裕がある（#1135）。
 *   この時刻を早めて待ちを延ばすときは、caseClock.test.ts が持ち時間との差を数え直す。
 */
export const LAST_START_SECONDS = 23 * 3600 + 38 * 60
/** 日付が変わってから流し始めるまでの余裕（サーバーと流す側の時計のずれを吸う）。 */
const AFTER_MIDNIGHT_SECONDS = 30

/**
 * 流し始める前に待つ時間（ミリ秒）。23:38 より前なら0。23:38 から後なら、翌日の 00:00:30 まで待つ（最長22分30秒）。
 * 準備の予約は本日の日付で置き、受付は受付した日の日付になるので、流している途中で日付をまたぐと、予約の日と受付の日がずれる。
 * それを避けるため、日付をまたぐおそれのある時間帯には流し始めず、日付が変わってから流す。
 */
export function waitBeforeDayChange(serverNow: Date): number {
  const now = secondsOfDay(serverNow)
  return now < LAST_START_SECONDS ? 0 : (24 * 3600 + AFTER_MIDNIGHT_SECONDS - now) * 1000
}

/**
 * 通し試験を流すジョブの、待ちを除いた全体の上限（秒）。CI が毎回、実際にかかった時間と比べ、超えたら失敗にする（checkJobBudget.ts。#1135）。
 * 持ち時間の根拠を「測った時点の値」で持つと、通し試験が増えても誰も気づけず、日付の変わり目の実行だけが打ち切られるため。
 * 決めた時点の実測の最長は、e2e が32分19秒（2026-12-24、run 51586076652）、撮影集が33分29秒（同、run 51584018162）で、約1.5倍にした。
 * 翌日に e2e が51分37秒になって超えたので、どちらも3つの組に分けて並べて流す（#1179。scripts/ci-e2e-tests.sh）。上限は組のジョブごとに当てる。
 * その後、撮影集（#1343・#1437）も通し試験（#1435）も6つの組に増やした。
 * また超えたら、組を増やす。持ち時間（timeout-minutes）を変えるなら、この値と一緒に見直す（関係は caseClock.test.ts が確かめる）。
 */
export const JOB_BUDGET_WITHOUT_WAIT_SECONDS = 50 * 60

/**
 * start から end までの秒数のうち、日付の変わり目の待ちの時間帯（waitBeforeDayChange が0でない 23:38〜24:00）を除いた数。
 * 実際には待たなかった実行でも除くので、その時間帯にかかった実行だけは少なめに数える（待ちを超過と取り違えないため）。
 * ほかの時間帯の実行が上限を確かめる。
 */
export function secondsWithoutWait(start: Date, end: Date): number {
  let count = 0
  for (let ms = start.getTime(); ms < end.getTime(); ms += 1000) {
    if (waitBeforeDayChange(new Date(ms)) === 0) count += 1
  }
  return count
}

/**
 * 予約の時刻：症例は P1 の再診 10:00（医師A）・P1 の栄養指導 10:40・P1' の再診 11:45（医師B）。予約は今より前の時刻に作れない（422 appointment-in-past）ので、
 * サーバーの今の時刻から先に、同じ並び（P1 の再診 → P1 の栄養指導 → P1' の再診）で置く。間は症例どおり（40分・105分）にし、日付をまたぐときだけ5分ずつに縮める。
 * waitBeforeDayChange で 23:38 から後に流し始めないので、ここに来る時刻は 23:38 の少し後まで（最後の予約は 23:55 まで）。
 * それでも 23:40 より後（23:41 以後）の時刻が来たら（待つ処理を通さずに呼んだとき）、本日の予約を3つ置けないので止める。
 */
export function appointmentTimes(serverNow: Date): [string, string, string] {
  const start = Math.ceil((minutesOfDay(serverNow) + 5) / 5) * 5
  const offsets = start + 105 <= 23 * 60 + 55 ? [0, 40, 105] : [0, 5, 10]
  if (start + (offsets[2] as number) > 23 * 60 + 55) {
    throw new Error('日付をまたぐ直前（23:40 より後）は、CASE-01 の本日の予約を置けません。waitBeforeDayChange で日付が変わるまで待ってから呼んでください')
  }
  return offsets.map((o) => hhmm(start + o)) as [string, string, string]
}
