// 検査漏れの作業（種類 missed_lab_follow_up）の、場合分けと文（docs/specs/missed-lab-follow-up.md 12.2〜12.7）。画面の部品を持たない。
// 「拾う」と読める文は、台帳の登録が有効で、条件を使っていて、検査を読めたときの、これから条件に当たりうる指示についてだけ書く（HZ-231。12.6）。
// 値がない・知らない値のときは、拾わない・確かめられない側の文にする。
import type { Conditions, LabOrder, OtherOpenTask, TaskDetail, TaskRow } from './api'
import { slashDate, sourceStateText, staffText } from './text'

export const LAB_KIND = 'missed_lab_follow_up'
export const VISIT_KIND = 'missed_visit_follow_up'
const LAB_CONDITION = 'lab_order_without_result'
/** 「次回の目安」の条件の符号（next-visit-follow-up.md 7.1）。 */
export const GUIDE_CONDITION = 'next_visit_unbooked'

const kindLabels: Readonly<Record<string, string>> = { [VISIT_KIND]: '受診中断', [LAB_KIND]: '検査の結果なし' }

/** 作業の種類の言葉（12.2）。知らない種類は「不明な種類（値）」。 */
export const kindLabel = (kind: string): string => (Object.hasOwn(kindLabels, kind) ? (kindLabels[kind] as string) : `不明な種類（${kind}）`)

/** K2 の見出し（12.4）。 */
export const taskHeading = (kind: string | null): string =>
  kind === LAB_KIND ? '検査の結果がない指示の対応' : kind === VISIT_KIND ? '受診中断の対応' : kind === null ? '作業の詳細' : `${kindLabel(kind)}の対応`

/** 「担当：…」。担当がなければ「担当なし」。 */
export const ownerText = (t: OtherOpenTask): string =>
  t.assignee === null ? '担当なし' : `担当：${staffText(t.assignee)}${t.assignee.valid ? '' : '・無効'}`

// ---- 結果の言葉（12.2・12.4） ----

const orderStateLabels: Readonly<Record<string, string>> = {
  no_result: '結び付いた結果がない',
  result_linked: '結果あり',
  order_ended: '指示は終わっている（取消など）',
  unknown: '確かめられない（指示を読めない）',
}
export const orderStateLabel = (state: string): string => (Object.hasOwn(orderStateLabels, state) ? (orderStateLabels[state] as string) : `不明な状態（${state}）`)

const inTask = (d: TaskDetail) => (d.labOrders ?? []).filter((o) => o.coverage === 'in_task')
const count = (orders: readonly LabOrder[], test: (o: LabOrder) => boolean) => orders.filter(test).length

/** 検査の日の言葉。日が決まっていない指示は「まだ受診がない（次回の受診時）」。 */
export function basisText(o: LabOrder): string {
  if (o.state === 'unknown') return o.basisDate === null ? '分かりません' : `${slashDate(o.basisDate)}（拾ったとき）`
  if (o.basisDate === null) return 'まだ受診がない（次回の受診時）'
  return `${slashDate(o.basisDate)}${o.due === 'next_visit' ? '（次回の受診時）' : ''}`
}

// ---- 閉じた後・取り消した後にどうなるか（12.6） ----

type Scene = 'ended' | 'notInUse' | 'settingUnreadable' | 'unreadable' | 'picks'

/** 上から見て、最初に当たる場合。labReadable が真と分かっているときだけ「拾う」。 */
export function sceneOf(d: TaskDetail): Scene {
  if (d.enrollment?.status !== 'active') return 'ended'
  if (d.labUnreadableReason === 'condition-not-in-use') return 'notInUse'
  if (d.labUnreadableReason === 'setting-unreadable') return 'settingUnreadable'
  return d.labReadable === true ? 'picks' : 'unreadable'
}

const SILENT = '結果のない指示が残っていても拾いません。「閉じた後も残っている患者」にも出ません。'
const notPicked: Readonly<Record<Exclude<Scene, 'picks'>, string>> = {
  ended: `台帳の登録を終えているので、${SILENT}`,
  notInUse: `「検査の結果なし」の条件をいまは使っていないので、${SILENT}`,
  settingUnreadable: `「検査の結果なし」の条件の設定が読めないので、${SILENT}`,
  unreadable: `この患者の検査をいまは読めないので、${SILENT}残りの指示は、本体で確かめてください。`,
}
const cancelNotPicked: Readonly<Record<Exclude<Scene, 'picks'>, string>> = {
  ended: 'ただし、台帳の登録を終えているので、新しい作業はできません。',
  notInUse: 'ただし、「検査の結果なし」の条件をいまは使っていないので、新しい作業はできません。',
  settingUnreadable: 'ただし、「検査の結果なし」の条件の設定が読めないので、新しい作業はできません。',
  unreadable: 'ただし、この患者の検査をいまは読めないので、新しい作業はできません。残りの指示は、本体で確かめてください。',
}
const retractNotPicked: Readonly<Record<Exclude<Scene, 'picks'>, string>> = {
  ended: '印を付けても、拾い直しません（台帳の登録を終えているため）。',
  notInUse: '印を付けても、いまは拾い直しません（「検査の結果なし」の条件を使っていないため）。',
  settingUnreadable: '印を付けても、いまは拾い直しません（「検査の結果なし」の条件の設定が読めないため）。',
  unreadable: '印を付けても、いまは拾い直しません（この患者の検査を読めないため）。',
}

/** 作業の理由の指示の数え分けと、先に出す2つの文。 */
function remaining(d: TaskDetail) {
  const orders = inTask(d)
  const unknown = count(orders, (o) => o.state === 'unknown')
  const notYetVisited = count(orders, (o) => o.state === 'no_result' && o.basisDate === null)
  return {
    unknown,
    notYetVisited,
    dated: count(orders, (o) => o.state === 'no_result' && o.basisDate !== null),
    uncovered: count(d.labOrders ?? [], (o) => o.coverage === 'uncovered'),
    unknownText: unknown === 0 ? '' : `確かめられない指示${unknown}件は、この後は拾いません。「閉じた後も残っている患者」にも出ません。結果を本体で確かめてください。`,
    notYetText: notYetVisited === 0 ? '' : `まだ受診がない指示（次回の受診時）${notYetVisited}件は、次の受診があるまで拾いません。`,
  }
}

export type AfterClose = { readonly text: string; readonly attention: boolean }

/** K6 の「閉じた後：」の文。当たるものがなければ null（行ごと出さない）。endEnrollment は、終えるか（null はまだ選んでいない。選ぶ欄が出ない職員は 'keep'）。 */
export function afterCloseText(d: TaskDetail, outcome: string | null, endEnrollment: 'end' | 'keep' | null, repickAfterClose: boolean): AfterClose | null {
  const scene = sceneOf(d)
  const r = remaining(d)
  const attention = (text: string) => ({ text: r.unknownText + text, attention: true })
  if (scene === 'ended') return attention(notPicked.ended)
  if (outcome === 'transferred' && endEnrollment === 'end') return attention(`台帳の登録も終えるので、${SILENT}`)
  if (outcome === 'transferred' && endEnrollment === null) {
    return { text: `${r.unknownText}台帳の登録も終えると、結果のない指示が残っていても拾いません。`, attention: scene !== 'picks' || r.unknown > 0 }
  }
  if (scene !== 'picks') return attention(notPicked[scene])

  // まだ受診がない指示の文は、受診の後に本当に拾うとき（まだ選んでいない・予約あり）だけ（臨床安全の R10）。
  const showNotYet = (outcome === null || outcome === 'appointment_booked') && r.notYetVisited > 0
  let text = r.unknownText + (showNotYet ? r.notYetText : '')
  if (outcome === 'appointment_booked' && r.dated > 0) {
    text += `${r.unknown > 0 || showNotYet ? 'この作業のほかの指示は' : 'この作業の指示は'}、予約の日から設定の日数がたっても結果がなければ、もう一度拾います（400日を過ぎた指示は拾いません）。`
  } else if (outcome !== null && outcome !== 'appointment_booked' && outcome !== 'lab_resolved' && r.dated + r.notYetVisited > 0) {
    text += `${r.unknown > 0 ? 'この作業のほかの指示は' : 'この作業の指示は'}、${repickAfterClose ? '閉じてから設定の日数がたつまでは、' : ''}条件に当たっても、新しい作業になりません。`
    if (r.uncovered === 0) text += '当たっている間は「閉じた後も残っている患者」に出ます。'
    if (repickAfterClose) text += '400日を過ぎた指示は、その後も拾いません。'
  }
  if (r.uncovered > 0) text += `この作業の理由にない${r.uncovered}件は、次の抽出でも条件に当たれば、新しい作業になります。`
  return text === '' ? null : { text, attention: r.unknown > 0 || showNotYet }
}

/** K7 の注意の文に続ける文。 */
export function afterCancelText(d: TaskDetail): string {
  const scene = sceneOf(d)
  const r = remaining(d)
  if (scene !== 'picks') return r.unknownText + cancelNotPicked[scene]
  const lead = r.unknownText + r.notYetText
  const next = r.dated + r.uncovered > 0 ? '次の抽出で条件に当たれば、新しい作業ができます。' : ''
  return lead + (lead !== '' && next !== '' ? 'ほかの指示は、' : '') + next
}

/** K5 の、拾い直しの文。出さない作業（開いている・取り消した・「結果を確かめた」で閉じた）は null。 */
export function afterRetractText(d: TaskDetail): string | null {
  if (d.status !== 'done' || d.outcome === 'lab_resolved') return null
  const scene = sceneOf(d)
  if (scene !== 'picks') return retractNotPicked[scene]
  const r = remaining(d)
  const lead = r.unknownText + r.notYetText
  const next = r.dated > 0 ? `${lead === '' ? 'この作業の結果のない指示は' : 'この作業のほかの、結果のない指示は'}、次の抽出で条件に当たれば、拾い直します。` : ''
  return lead + next || null
}

/** 結果がないまま条件から外れた作業か。 */
export const isDropped = (d: TaskDetail) => d.matchState === 'no_longer_matching' && d.labReasonsResolved !== true

/** その作業を取り消したら「拾い直します」と書けるか（基準の日がある指示だけが残り、確かめられない指示がない）。 */
export function repicksAfterCancel(d: TaskDetail): boolean {
  const r = remaining(d)
  return sceneOf(d) === 'picks' && r.dated > 0 && r.notYetVisited === 0 && r.unknown === 0
}

/** 「結果を確かめた」を選べない理由（12.6 の表。上から最初に当たるもの）。選べるなら null。 */
export function labResolvedBlocked(d: TaskDetail): string | null {
  const memo = '結果を本体で確かめたなら、「その他」とメモで閉じてください。'
  const orders = inTask(d)
  if (d.labUnreadableReason === 'condition-not-in-use' || d.labUnreadableReason === 'setting-unreadable') {
    const why = d.labUnreadableReason === 'setting-unreadable' ? '（設定を読めない）' : ''
    return `選べません：「検査の結果なし」の条件をいまは使っていない${why}ため、確かめられません。${memo}`
  }
  if (d.enrollment?.status !== 'active') return `選べません：台帳の登録を終えているため、抽出で確かめられません。${memo}`
  if (d.matchState === 'unreadable' || d.matchState === 'out_of_scope') return `選べません：最後の抽出で、この患者の指示を確かめられませんでした。${memo}`
  if (isDropped(d)) return '選べません：結果のないまま条件から外れた指示があります。'
  if (d.labReadable !== true) {
    return d.labUnreadableReason === 'source-unavailable'
      ? '選べません：いまの結果を読めません。［やめる］で窓を閉じ、「検査の指示」の［読み直す］を押してください。急ぐときは、結果を本体で確かめて、「その他」とメモで閉じてください。'
      : `選べません：この患者の検査の記録を読めません。${memo}`
  }
  if (orders.some((o) => o.state === 'unknown')) return `選べません：確かめられない指示があります。${memo}`
  if (d.matchState === 'no_longer_matching') {
    return orders.some((o) => o.state === 'no_result') ? '選べません：抽出の後に変わり、結び付いた結果のない指示があります。一覧の［抽出し直す］の後に確かめてください。' : null
  }
  return '選べません：まだ結果のない指示があります。結果を結び付けた直後なら、一覧の［抽出し直す］の後に選べます。'
}

/** 窓の、理由の外の指示の行。検査を読めたときはいま読んだ数、読めないときは抽出の数（今の数として読ませない）。 */
export function uncoveredLine(d: TaskDetail): string | null {
  if (d.labReadable === true) {
    const n = remaining(d).uncovered
    return n === 0 ? null : `この作業の理由にない、結果のない指示がほかに${n}件あります。`
  }
  const n = d.uncoveredOrderCount ?? 0
  return n === 0 ? null : `最後に確かめたときは、この作業の理由にない、結果のない指示がほかに${n}件ありました。`
}

/** 窓の、この作業の指示の行（3件まで。4件目からは「ほかN件」）。検査を読めないときは、拾った理由の検査の日だけ。 */
export function ordersLine(d: TaskDetail): string {
  const readable = d.labReadable === true
  const all = readable
    ? inTask(d).map((o) => `検査の日 ${basisText(o)}（${orderStateLabel(o.state)}）`)
    : d.triggerDates.map((date) => `検査の日 ${date === null ? '分かりません' : slashDate(date)}`)
  const shown = all.slice(0, 3).join('、')
  return `この作業の指示：${shown}${all.length > 3 ? `、ほか${all.length - 3}件` : ''}${readable ? '' : '。いまの結果は分かりません'}`
}

// ---- 検査を読まない・読めないとき（12.5） ----

export type UnreadText = { readonly kind: 'text' | 'error'; readonly text: string; readonly retry: boolean }

/** 「検査の指示」の節の、読んでいない・読めないわけ。どの文も「指示がない」とは読ませない（UI-6-10）。 */
export function labUnreadText(d: TaskDetail, main: string): UnreadText {
  const reason = d.labUnreadableReason
  const tail = `ため、指示と結果を読んでいません）。いまの状態は、${main}の患者の画面で確かめてください。`
  if (reason === 'condition-not-in-use') return { kind: 'text', text: `分かりません（「検査の結果なし」の条件を使っていない${tail}`, retry: false }
  if (reason === 'setting-unreadable') return { kind: 'text', text: `分かりません（「検査の結果なし」の条件の設定が読めない${tail}`, retry: false }
  if (!d.patient.readable) return { kind: 'text', text: '分かりません（連携元を読めません）', retry: reason === 'source-unavailable' }
  if (reason === 'source-state') return { kind: 'text', text: `分かりません（${sourceStateText(d.patient) ?? '連携元での状態が不明'}のため、指示と結果を読んでいません）。`, retry: false }
  if (reason === 'source-unavailable')
    return { kind: 'error', text: '検査の指示と結果を読み込めませんでした（指示がないのではありません）。時間をおいて［読み直す］を押してください。', retry: true }
  if (reason === 'malformed') return { kind: 'error', text: '検査の記録の形が正しくないため、読めませんでした（指示がないのではありません）。管理者に知らせてください。', retry: false }
  return { kind: 'error', text: `検査の指示と結果を読めませんでした（理由：${reason ?? '不明'}。指示がないのではありません）。`, retry: true }
}

// ---- 一覧（12.3） ----

/** 注意の印「結果のない指示が残っている」を付ける行か。 */
export const resultsRemain = (t: TaskRow): boolean =>
  t.kind === LAB_KIND && t.matchState === 'no_longer_matching' && (t.labReasonsResolved !== true || (t.uncoveredOrderCount ?? 0) > 0)

/** 検査の条件をいま使っていないと分かっているか（分からないときは偽）。 */
export function labConditionOff(c: Conditions | null): boolean {
  const lab = c?.conditions.find((x) => x.kind === LAB_CONDITION)
  return lab !== undefined && !lab.inUse
}

/** 表の上の、拾えない漏れの1行（12.3 の表）。受診中断と検査の両方の例を出す。どの条件を使っているか分からないときは、例を並べない。 */
export function limitationLine(c: Conditions): string {
  const used = c.conditions.filter((x) => x.inUse)
  if (used.length === 0) {
    const failsafe = c.conditions.some((x) => x.source === 'failsafe')
    return `いまは何も拾っていません（${failsafe ? '抽出の条件の設定が読めないため' : '抽出の条件を1つも使っていないため'}）。`
  }
  const has = (kind: string) => used.some((x) => x.kind === kind)
  const [overdue, since, lab] = [has('appointment_overdue'), has('since_last_visit'), has(LAB_CONDITION)]
  // 次回の目安は、受診が戻った患者も拾うので、「別の用件で受診した患者」を例に出さない（最終受診からの期間も使うときは、広い方の例のまま。next-visit-follow-up.md 12.4）。
  if (has(GUIDE_CONDITION) && !since) {
    const missed = ['次回の目安も予約もない患者', '別の用件の予約がある患者', ...(overdue ? [] : ['予約したが来院しなかった患者'])]
    return `ここに出ない漏れもあります（${[...missed, lab ? '次の受診がまだない検査の指示' : '検査の結果がない指示'].join('、')}など）`
  }
  const visit = since ? ['別の用件の受診や予約がある患者'] : overdue ? ['予約を取り消したままの患者', '別の用件で受診した患者'] : lab ? ['受診の途切れた患者'] : null
  if (visit === null) return 'ここに出ない漏れもあります'
  const labs = !lab ? ['検査の結果がない指示'] : overdue && !since ? ['次の受診がまだない検査の指示'] : ['次の受診がまだない検査の指示', '一部だけ届いた結果']
  return `ここに出ない漏れもあります（${[...visit, ...labs].join('、')}など）`
}
