// 検査の指示の表示の形（docs/specs/lab-orders-ui.md 4.6節）。面L1・画面L2・段L5・時系列で同じ文を使う。
import { formatServiceDate } from '../reception/format'
import type { LabAvailability, LabContent, LabDestination, LabTiming } from './api'

export const specimenLabels: Record<string, string> = { blood: '血液', urine: '尿', other: 'その他' }

/** 検体の文字。値がない（マスタに引けない）ときは「検体：不明」と読めるよう「不明」を返す。知らない値は値ごと出す。 */
export function specimenText(specimen: string | null): string {
  if (specimen === null) return '不明'
  return specimenLabels[specimen] ?? `不明な検体（${specimen}）`
}

/** 1つの指示の検査を、検体ごとにまとめる（4.6）：「血液：HbA1c、空腹時血糖／尿：尿一般」。検体の中は足した順（行の番号の順）。 */
export function groupBySpecimen(items: readonly { readonly itemNo: number; readonly name: string; readonly specimen: string | null; readonly code?: string }[], withCode = false): string {
  const groups = new Map<string, string[]>()
  for (const i of [...items].sort((a, b) => a.itemNo - b.itemNo)) {
    const key = i.specimen === null ? '検体：不明' : specimenText(i.specimen)
    const label = withCode && i.code !== undefined ? `${i.name}（${i.code}）` : i.name
    groups.set(key, [...(groups.get(key) ?? []), label])
  }
  return [...groups.entries()].map(([k, names]) => `${k === '検体：不明' ? k + '　' : k + '：'}${names.join('、')}`).join('／')
}

export const destinationLabels: Record<LabDestination, string> = { outside: '外注', inside: '院内' }

export const timingLabels: Record<LabTiming, string> = { same_day: '当日', next_visit: '次回の受診時', date: '日付を決める' }

/** 検査の日の表示（4.6）：「当日」「次回の受診時」「日付 2027/01/08（金）」。選んでいなければ「未選択」。 */
export function timingText(timing: LabTiming | null, scheduledOn: string | null): string {
  if (timing === null) return '未選択'
  if (timing === 'date') return `日付 ${scheduledOn === null ? '（未入力）' : formatServiceDate(scheduledOn)}`
  return timingLabels[timing]
}

/**
 * 選んだ検査の日の種類ごとに、どこに「本日の検査あり」と出るか（4.4。ZERO の決まった動きの説明で、判断を促す文ではない）。
 * orderedOn は指示の日（受付の診療日。YYYY-MM-DD）。
 */
export function whereShownText(timing: LabTiming | null, orderedOn: string, scheduledOn: string | null): string | null {
  if (timing === 'same_day') return 'この受付に「本日の検査あり」と出ます'
  if (timing === 'next_visit')
    return `この患者の次の受診日（${orderedOn.replaceAll('-', '/')} より後の最初の受付）に「本日の検査あり」と出ます。予定の受診の前に別の用件で受診すると、その受診に出ます`
  if (timing === 'date') {
    if (scheduledOn === null || scheduledOn === '') return null
    return `${formatServiceDate(scheduledOn)}の受付に「本日の検査あり」と出ます。その日に受付がなければ、どこにも出ません`
  }
  return null
}

/** 確定の後の知らせの、出る先の部分（5節。検査の日の種類で替える）。 */
export function shownAfterFinalizeText(timing: LabTiming | null, orderedOn: string, scheduledOn: string | null): string {
  if (timing === 'same_day') return 'この受付に「本日の検査あり」と出ます。'
  if (timing === 'next_visit') return `次回の受診時の受付（${orderedOn.replaceAll('-', '/')} より後の最初の受付）に「本日の検査あり」と出ます。`
  if (timing === 'date' && scheduledOn !== null) return `${formatServiceDate(scheduledOn)}の受付に「本日の検査あり」と出ます。`
  return ''
}

/** 進み具合（4.6）。知らない値は隠さず「不明な状態（値）」。 */
export function progressText(progress: string): string {
  if (progress === 'Ordered') return '指示済み'
  if (progress === 'ResultAvailable') return '結果あり'
  return `不明な状態（${progress}）`
}

/** 取消の区分（処方の取消の時系列の表示と同じ言葉。6節）。 */
export const cancelCauseLabels: Record<string, string> = { mixup: '取り違え（別の患者・別の受付に確定した）', other: 'その他' }

export function cancelCauseText(cause: string): string {
  return cancelCauseLabels[cause] ?? `不明な区分（${cause}）`
}

/** 行の印（4.7）。 */
export const availabilityLabels: Record<Exclude<LabAvailability, 'ok'>, string> = {
  unavailable: '選び直しが要る：この検査は今の検査マスタで使えません',
  'not-in-current-release': '選び直しが要る：検査の一覧の版が変わりました。行を消して選び直してください',
}

/** 古い表示の文（6節）。今日の受付の「本日の検査あり」に出ている指示を取消すときに出す。 */
export const staleDisplayText =
  '看護師の画面（本日の検査）と受付一覧は、読み直すまで前の内容のままです。採血の用意が始まっていれば、看護師に伝えてください。'

/** 出し直しの文（6節）。区分「取り違え」のときだけ出す。段ごとの配列。 */
export const reissueTexts: readonly string[] = [
  '取消は、正しい患者への指示ではありません。正しい患者への検査の指示は、まだ出ていません。',
  '正しい患者に今日の受付があり、記録の確定の前（「診察終了」の前）なら、その受付の検査の面から新しく出してください。',
  '今日の受付がない、または記録を確定した後なら、今の ZERO には、その患者の次の受診に向けて指示を出す方法がありません。ZERO の外で控え、次の受診のときに出してください。',
]

/** 指示の日・確定の日時を並べる（段L5・面L1 の上の行）。今日なら「本日（…）」。 */
export function orderedOnText(orderedOn: string, today: string | null): string {
  return orderedOn === today ? `本日（${orderedOn.replaceAll('-', '/')}）` : formatServiceDate(orderedOn)
}

/** 指示の日の古い順、同じ日は確定の早い順（9節。サーバーは確定の日時の順で返すので、画面で並べる）。 */
export function sortDue<T extends { readonly orderedOn: string; readonly finalizedAt: string }>(items: readonly T[]): T[] {
  return [...items].sort((a, b) => (a.orderedOn === b.orderedOn ? Date.parse(a.finalizedAt) - Date.parse(b.finalizedAt) : a.orderedOn < b.orderedOn ? -1 : 1))
}

/** 指示の中身の1行（4.6：検査の日・外注か院内か）。 */
export function contentLineOf(c: Pick<LabContent, 'timing' | 'scheduledOn' | 'destination'>): string {
  return `${timingText(c.timing, c.scheduledOn)}　${c.destination === null ? '外注・院内：未選択' : destinationLabels[c.destination]}`
}
