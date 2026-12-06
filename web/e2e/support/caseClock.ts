// CASE-01 の時刻の扱い（#396）。壁の時計で決まる部分を、時刻を引数に取る関数にまとめ、単体の試験（caseClock.test.ts）で確かめる。
// 時刻は Asia/Tokyo で読む（開発用の医療機関の時間帯。サーバーの serverToday もこの日付）。

/** Asia/Tokyo の「時:分:秒」を、その日の0時からの秒に。 */
function secondsOfDay(at: Date): number {
  const [h, m, s] = new Intl.DateTimeFormat('en-GB', { timeZone: 'Asia/Tokyo', hour: '2-digit', minute: '2-digit', second: '2-digit', hourCycle: 'h23' })
    .format(at)
    .split(':')
  return Number(h) * 3600 + Number(m) * 60 + Number(s)
}

/** Asia/Tokyo の「時:分」を、その日の0時からの分に。 */
export function minutesOfDay(at: Date): number {
  return Math.floor(secondsOfDay(at) / 60)
}

const hhmm = (minutes: number): string => `${String(Math.floor(minutes / 60)).padStart(2, '0')}:${String(minutes % 60).padStart(2, '0')}`

/** 日付をまたぐ前に流し始めてよい最後の時刻（この時刻から後は、日付が変わるまで待つ）。試験の持ち時間（5分）と予約を置ける最後（23:55）に余裕を持たせた。 */
export const LAST_START_SECONDS = 23 * 3600 + 30 * 60
/** 日付が変わってから流し始めるまでの余裕（サーバーと流す側の時計のずれを吸う）。 */
const AFTER_MIDNIGHT_SECONDS = 30

/**
 * 流し始める前に待つ時間（ミリ秒）。23:30 より前なら0。23:30 から後なら、翌日の 00:00:30 まで待つ（最長30分30秒）。
 * 準備の予約は本日の日付で置き、受付は受付した日の日付になるので、流している途中で日付をまたぐと、予約の日と受付の日がずれる。
 * それを避けるため、日付をまたぐおそれのある時間帯には流し始めず、日付が変わってから流す。
 */
export function waitBeforeDayChange(serverNow: Date): number {
  const now = secondsOfDay(serverNow)
  return now < LAST_START_SECONDS ? 0 : (24 * 3600 + AFTER_MIDNIGHT_SECONDS - now) * 1000
}

/**
 * 予約の時刻：症例は P1 の再診 10:00（医師A）・P1 の栄養指導 10:40・P1' の再診 11:45（医師B）。予約は今より前の時刻に作れない（422 appointment-in-past）ので、
 * サーバーの今の時刻から先に、同じ並び（P1 の再診 → P1 の栄養指導 → P1' の再診）で置く。間は症例どおり（40分・105分）にし、日付をまたぐときだけ5分ずつに縮める。
 * waitBeforeDayChange で 23:30 より後に流し始めないので、ここに来る時刻は 23:30 より前（最後の予約は 23:45 まで）。
 * それでも 23:40 より後の時刻が来たら（待つ処理を通さずに呼んだとき）、本日の予約を3つ置けないので止める。
 */
export function appointmentTimes(serverNow: Date): [string, string, string] {
  const start = Math.ceil((minutesOfDay(serverNow) + 5) / 5) * 5
  const offsets = start + 105 <= 23 * 60 + 55 ? [0, 40, 105] : [0, 5, 10]
  if (start + (offsets[2] as number) > 23 * 60 + 55) {
    throw new Error('日付をまたぐ直前（23:40 より後）は、CASE-01 の本日の予約を置けません。waitBeforeDayChange で日付が変わるまで待ってから呼んでください')
  }
  return offsets.map((o) => hhmm(start + o)) as [string, string, string]
}
