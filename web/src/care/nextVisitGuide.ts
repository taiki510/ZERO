// 「次回の目安」による抽出（#561）の、場合分けと文（docs/specs/next-visit-follow-up.md 12節）。画面の部品を持たない。
// 読めない・知らない値のときは「目安がない」と読める文にしない（UI-6-10）。受診の有無は、日付があるときだけ書く（HZ-219）。
import type { Conditions, NextVisitGuide, TaskDetail } from './api'
import { GUIDE_CONDITION, VISIT_KIND } from './labFollowUp'
import { dateWithWeekday, slashDate, sourceStateText, tokyoParts } from './text'

// ---- K2 の節（12.2） ----

export type GuideRow = { readonly term: string; readonly text: string; /** 目安の後に受診がある（連絡の前に確かめる。HZ-243）。 */ readonly visited?: boolean }

export type GuideView =
  /** 節ごと出さない。 */
  | { readonly kind: 'hidden' }
  /** 読んでいない・読めないわけ。 */
  | { readonly kind: 'text' | 'error'; readonly text: string; readonly retry: boolean }
  /** 医師が「出さない」とした。 */
  | { readonly kind: 'withdrawn'; readonly text: string; readonly rows: readonly GuideRow[] }
  | { readonly kind: 'rows'; readonly rows: readonly GuideRow[]; /** 目安の後の予約がないか（予約への案内を出す）。 */ readonly unbooked: boolean }

const hasGuideReason = (d: TaskDetail) => d.triggerConditions.includes(GUIDE_CONDITION)

/** YYYY-MM-DD どうしの日数の差（b − a）。時計も時差も使わない。 */
function daysBetween(a: string, b: string): number | null {
  const [x, y] = [a, b].map((s) => (/^\d{4}-\d{2}-\d{2}$/.test(s) ? Date.parse(`${s}T00:00:00Z`) : Number.NaN))
  return Number.isNaN(x) || Number.isNaN(y) ? null : Math.round((y - x) / 86400000)
}

/** 目安の日と、今日との差。今日はサーバーの今日（端末の時計を使わない）。 */
function targetText(target: string | null, today: string | null): string {
  if (target === null) return '分かりません'
  const days = today === null ? null : daysBetween(target, today)
  if (days === null) return dateWithWeekday(target)
  return `${dateWithWeekday(target)}　${days === 0 ? '今日です' : days > 0 ? `${days}日過ぎています` : `あと${-days}日`}`
}

function bookingText(g: NextVisitGuide): string {
  if (g.state === 'unbooked' && g.category === 'not_booked') return '予約を取らなかった'
  if (g.state === 'unbooked' && g.category === 'cancelled') return '予約を取り消した'
  if (g.state === 'unbooked') return `不明な状態（${g.category ?? '区分なし'}）`
  if (g.state === 'booked') return '今日以後の予約があります。日時は下の「予定の経過」で確かめてください。予約の種類（診察・栄養指導）は、この画面では分かりません。'
  if (g.state === 'noshow_only') return '来院しなかった予約だけがあります（来院せず、または日が過ぎても予約済みのまま）。'
  return `不明な状態（${g.state ?? '状態なし'}）`
}

/** 読めない・読まないとき。上から最初に当たるもの。登録を終えたことは、サーバーがほかの理由より先に決める。 */
function unreadView(d: TaskDetail, reason: string | null): GuideView {
  const plain = (text: string): GuideView => ({ kind: 'text', text, retry: false })
  if (reason === 'enrollment-ended') return plain('台帳の登録を終えているため、次回の目安は読んでいません。')
  if (reason === 'condition-not-in-use') return hasGuideReason(d) ? plain('分かりません（「次回の目安」の条件をいまは使っていないため、読んでいません）。') : { kind: 'hidden' }
  if (reason === 'setting-unreadable') return plain('分かりません（「次回の目安」の条件の設定が読めないため、読んでいません）。管理者に知らせてください。')
  if (!d.patient.readable) return plain('分かりません（連携元を読めません）。')
  if (reason === 'source-state') return plain(`分かりません（${sourceStateText(d.patient) ?? '連携元での状態が不明'}のため、読んでいません）。`)
  if (reason === 'source-unavailable')
    return { kind: 'error', text: '次回の目安を読み込めませんでした（目安がないのではありません）。時間をおいて［読み直す］を押してください。', retry: true }
  if (reason === 'malformed') return { kind: 'error', text: '次回の目安の記録の形が正しくないため、読めませんでした（目安がないのではありません）。管理者に知らせてください。', retry: false }
  return { kind: 'error', text: `次回の目安を読めませんでした（理由：${reason ?? '不明'}。目安がないのではありません）。`, retry: true }
}

export function guideView(d: TaskDetail): GuideView {
  if (d.kind !== VISIT_KIND) return { kind: 'hidden' }
  const g = d.nextVisitGuide
  if (g === null) return unreadView(d, null)
  if (!g.readable) return unreadView(d, g.unreadableReason)
  if (g.state === 'none') return { kind: 'text', text: '次回の目安の記録はありません（1,200日以内）。', retry: false }
  const visit = g.latestVisitAfterBase
  if (g.state === 'withdrawn') {
    return {
      kind: 'withdrawn',
      text: `${g.baseDate === null ? '最後の受診' : `${dateWithWeekday(g.baseDate)}の受診`}で、医師が次回の目安を出さないことにしています。連絡してよいかを、先に医師に確かめてください。`,
      rows: visit === null ? [] : [{ term: 'その後の受診', text: dateWithWeekday(visit) }],
    }
  }
  return {
    kind: 'rows',
    unbooked: g.state === 'unbooked',
    rows: [
      { term: '次回の目安の日', text: targetText(g.targetDate, d.serverToday) },
      { term: '目安を記録した受診', text: g.baseDate === null ? '分かりません' : dateWithWeekday(g.baseDate) },
      { term: '目安の後の予約', text: bookingText(g) },
      { term: '目安の後の受診', text: visit === null ? 'なし（400日以内）' : dateWithWeekday(visit), visited: visit !== null && g.state === 'unbooked' },
    ],
  }
}

/** 印（いつの抽出のものかを付ける。いま読んだ目安と食い違って見えることがあるため）。 */
export function visitMarkText(d: TaskDetail): string | null {
  if (d.matchStateText === null) return null
  const asOf = d.matchStateAsOf === null ? '抽出の日は分かりません' : `${slashDate(d.matchStateAsOf)} の抽出`
  return `${d.status === 'open' ? '印' : '閉じる前の印'}（${asOf}）：${d.matchStateText}`
}

// ---- K6 閉じる窓（12.3） ----

const enrolled = (d: TaskDetail) => d.enrollment?.status === 'active'
const CLOSE_AS_OTHER = '受診を本体で確かめたなら、「その他」とメモで閉じてください。'
const visitConditions = ['appointment_overdue', 'since_last_visit', GUIDE_CONDITION]

/** 受診中断の条件を使っているかの、条件の表示から分かること。unknown は、まだ読めていない・読めなかった・応答に足りない。 */
export type VisitConditions = 'inUse' | 'off' | 'settingUnreadable' | 'unknown'

export function visitConditionsState(c: Conditions | null): VisitConditions {
  const visits = c?.conditions.filter((x) => x.kind !== null && visitConditions.includes(x.kind)) ?? []
  if (visits.some((x) => x.inUse)) return 'inUse'
  if (visits.length !== visitConditions.length) return 'unknown'
  return visits.some((x) => x.source === 'failsafe') ? 'settingUnreadable' : 'off'
}

/** 条件を1つも使っていない間は、抽出し直しても印が変わらない。効かない操作を頼まず、いま閉じる道を書く。 */
const CONDITIONS_OFF = `受診中断の条件をいまは1つも使っていないので、抽出し直しても変わりません。${CLOSE_AS_OTHER}`

/** 抽出が「数える予定」にする状態のうち、来院せず（noshow）でないもの（ExtractionRules.IsExpectedToday と同じ）。 */
const EXPECTED_STATES: readonly string[] = ['pending', 'booked', 'arrived', 'checked-in', 'fulfilled']

/** 今日の予約があり、先の予約がないか（「先の予約がなく」と書くと、今日の予約と食い違って読める。#1058）。今日はサーバーの今日。 */
function expectedTodayOnly(d: TaskDetail): boolean {
  const today = d.serverToday
  if (today === null) return false
  const expected = d.appointments.some((a) => a.date === today && EXPECTED_STATES.includes(a.status))
  return expected && !d.appointments.some((a) => a.date > today && (a.status === 'noshow' || EXPECTED_STATES.includes(a.status)))
}

/**
 * 「受診を確かめた」を選べない理由。選べるなら null。選べるかはサーバーの visitConfirmable だけで決め、印と今日の予約は理由の文を分けるのにだけ使う。
 * 条件を使っているかが分からないときは、［抽出し直す］を案内する文にする。
 */
export function visitConfirmedBlocked(d: TaskDetail, conditions: VisitConditions): string | null {
  if (d.visitConfirmable) return null
  if (!enrolled(d)) return `選べません：台帳の登録を終えているため、抽出で確かめられません。${CLOSE_AS_OTHER}`
  // 条件を1つも使っていないときと、設定が読めないときは、抽出し直しても印が変わらない。
  const stopped = conditions === 'off' || conditions === 'settingUnreadable'
  const today = expectedTodayOnly(d)
  if (d.matchState === 'no_longer_matching') {
    const why = today ? '今日の予約の受診は、まだ確かめられていません。' : '先の予約がなく、受診が戻ったことも確かめられていません。'
    return `選べません：次回の目安が変わったか、取り除かれただけです。${why}いまの目安を見て、連絡が要らなければ「その他」とメモで閉じてください。`
  }
  if (d.matchState === 'matching') {
    const lead = today
      ? `今日の予約がありますが、最後の抽出${asOfText(d)}では、その受診をまだ確かめられていません。`
      : `最後の抽出${asOfText(d)}では、先の予約がなく、受診が戻ったことも確かめられていません。`
    const next = today
      ? '受診が記録された後に、一覧の［抽出し直す］を押すと選べることがあります。'
      : '予約や受診が後から入ったなら、一覧の［抽出し直す］の後に選べることがあります。'
    return `選べません：${lead}${stopped ? CONDITIONS_OFF : next}`
  }
  if (d.matchState === 'unreadable' || d.matchState === 'out_of_scope') return `選べません：最後の抽出で、この患者の記録を確かめられませんでした。${CLOSE_AS_OTHER}`
  return `選べません：この作業は、作った後の抽出でまだ確かめていません。${stopped ? CONDITIONS_OFF : '一覧の［抽出し直す］の後に選べることがあります。'}`
}

const asOfText = (d: TaskDetail) => (d.matchStateAsOf === null ? '' : `（${slashDate(d.matchStateAsOf)}）`)

const FIRST = '次の予約を取れないか、医師が新しい目安を記録するかを、先に確かめてください。'

/** 今の事実（1段落目）。上から最初に当たるもの。日付はどれも日本時間の日付（YYYY-MM-DD なので文字のまま比べられる）。 */
function factText(d: TaskDetail, g: NextVisitGuide): string {
  const created = tokyoParts(d.createdAt)?.date ?? null
  const since = (date: string | null) => date !== null && created !== null && date >= created
  const visit = g.latestVisitAfterBase
  if (visit !== null && since(visit)) return `目安の後の受診（${slashDate(visit)}）はありますが、次回の目安の後の予約がありません。${FIRST}`
  if (g.baseDate !== null && since(g.baseDate)) return `この作業を作った日以後の受診（${slashDate(g.baseDate)}）で記録した次回の目安の後に、予約がありません。${FIRST}`
  // visitConfirmable は最後の抽出の値で、先の予約があっただけでも真になる。受診があった根拠にはせず、根拠が古いことを知らせるのにだけ使う（HZ-219）。
  if (d.visitConfirmable) {
    const lead = `この作業を作った日${created === null ? '' : `（${slashDate(created)}）`}以後の受診は見つからず、次回の目安の後の予約もありません。`
    return enrolled(d)
      ? `${lead}最後の抽出${asOfText(d)}の後に、予約や受診が取り消されたことがあります。「受診を確かめた」を選ぶ前に、一覧の［抽出し直す］で確かめ直してください。`
      : `${lead}${CLOSE_AS_OTHER}`
  }
  if (visit !== null) return `目安の後の受診（${slashDate(visit)}。この作業を作る前）はありますが、次回の目安の後の予約がありません。${FIRST}`
  return '次回の目安の後の予約がありません。'
}

const SILENT = '次回の目安の後の予約がないままでも、もう拾いません。一覧の「閉じた後も残っている患者」にも出ません。'

/**
 * 目安の漏れが残っている受診中断の作業を閉じるときの知らせ（今の事実と、閉じた後）。出さないときは null。
 * endEnrollment は、台帳の登録も終えるか（null はまだ選んでいない。選ぶ欄が出ない職員は 'keep'）。
 */
export function guideAfterClose(d: TaskDetail, outcome: string | null, endEnrollment: 'end' | 'keep' | null): { readonly fact: string; readonly after: string } | null {
  const g = d.nextVisitGuide
  if (d.kind !== VISIT_KIND || g === null || !g.readable || g.state !== 'unbooked' || g.overdue !== true || outcome === 'appointment_booked') return null
  const moving = outcome === 'transferred' && endEnrollment !== 'keep'
  const after = !enrolled(d)
    ? `台帳の登録を終えているので、${SILENT}`
    : moving
      ? `台帳の登録も${endEnrollment === 'end' ? '終えるので' : '終えると'}、${SILENT}`
      : '次の抽出の後もこのままなら、新しい作業になるか、一覧の「閉じた後も残っている患者」に出ます。欄に出るだけのときは、担当が付きません。'
  return { fact: factText(d, g), after }
}

// ---- 閉じる・取り消す・誤記の印の窓の、「拾う」かどうかの文（#1058。missed-lab-follow-up.md 12.6 の受診中断版） ----
// 「拾う」「新しい作業ができる」と読める文は、拾う条件がそろっていると分かっているときだけ出す（HZ-231）。値がない・知らない値は、拾うと書かない側に倒す。

type VisitScene = 'ended' | 'off' | 'settingUnreadable' | 'sourceState' | 'unreadable' | 'unknown' | 'notConfirmed' | 'picks'

/** 次回の目安を読めなくても、この理由なら、患者の記録が読めないとは言わない（条件・台帳の側で決まる）。 */
const NOT_PATIENT_REASONS: readonly (string | null)[] = ['condition-not-in-use', 'setting-unreadable', 'enrollment-ended']

/** 上から見て、最初に当たる場面。目安が読めていれば、条件の表示によらず、条件を使っている（目安は条件を使うときだけ読む）。 */
function visitScene(d: TaskDetail, conditions: VisitConditions): VisitScene {
  if (!enrolled(d)) return 'ended'
  const guide = d.nextVisitGuide
  const guideRead = guide?.readable === true
  if (!guideRead && conditions === 'off') return 'off'
  if (!guideRead && conditions === 'settingUnreadable') return 'settingUnreadable'
  if (d.patient.readable && d.patient.sourceState !== 'readable') return 'sourceState'
  if (!d.patient.readable || (!guideRead && !NOT_PATIENT_REASONS.includes(guide?.unreadableReason ?? null))) return 'unreadable'
  if (!guideRead && conditions === 'unknown') return 'unknown'
  // 検査の記録の形の崩れなど、この作業の応答に出ない理由で判定されなかった患者。閉じた作業の印は閉じる前のものなので使わない。
  if (d.status === 'open' && (d.matchState === 'unreadable' || d.matchState === 'out_of_scope')) return 'notConfirmed'
  return 'picks'
}

const stateText = (d: TaskDetail) => sourceStateText(d.patient) ?? '連携元での状態が不明'

/** K7 の注意の文に続ける文。 */
export function visitCancelText(d: TaskDetail, conditions: VisitConditions): string {
  switch (visitScene(d, conditions)) {
    case 'ended':
      return 'ただし、台帳の登録を終えているので、新しい作業はできません。'
    case 'off':
      return 'ただし、受診中断の条件をいまは1つも使っていないので、新しい作業はできません。'
    case 'settingUnreadable':
      return 'ただし、受診中断の条件の設定が読めないので、新しい作業はできません。'
    case 'sourceState':
      return `ただし、${stateText(d)}のため、新しい作業はできません。`
    case 'unreadable':
      return 'ただし、この患者の記録をいまは読めないので、新しい作業はできません。受診と予約は、本体で確かめてください。'
    case 'unknown':
      return '受診中断の条件を使っているかを確かめられないので、新しい作業ができるかは分かりません。'
    case 'notConfirmed':
      return '最後の抽出でこの患者の記録を確かめられなかったので、新しい作業ができるかは分かりません。'
    case 'picks':
      return '次の抽出で条件に当たれば、新しい作業ができます。'
  }
}

/** K5 の、拾い直しの文。対応済みの作業だけ（開いている・取り消した作業は、印を付けても拾い直しが変わらないので null）。 */
export function visitRetractText(d: TaskDetail, conditions: VisitConditions): string | null {
  if (d.status !== 'done') return null
  switch (visitScene(d, conditions)) {
    case 'ended':
      return '印を付けても、拾い直しません（台帳の登録を終えているため）。'
    case 'off':
      return '印を付けても、いまは拾い直しません（受診中断の条件を1つも使っていないため）。'
    case 'settingUnreadable':
      return '印を付けても、いまは拾い直しません（受診中断の条件の設定が読めないため）。'
    case 'sourceState':
      return `印を付けても、いまは拾い直しません（${stateText(d)}のため）。`
    case 'unreadable':
      return '印を付けても、いまは拾い直しません（この患者の記録を読めないため）。'
    case 'unknown':
      return '印を付けた後に拾い直すかは、分かりません（受診中断の条件を使っているかを確かめられないため）。'
    case 'notConfirmed':
    case 'picks':
      // 同じ患者の新しい作業や、後から閉じた作業があると拾い直さない（画面はそのどちらも知らない）ので、言い切らない。
      return '次の抽出で条件に当たれば、拾い直すことがあります。'
  }
}

const NOT_PICKED = '受診が途切れたままでも拾いません。一覧の「閉じた後も残っている患者」にも出ません。'

/**
 * K6 の「閉じた後：」の文のうち、目安の漏れの知らせ（guideAfterClose）が出ないときの、拾わない場面のもの。出さないときは null。
 * 分からない場面と拾う場面では出さない（この窓は、拾うとも書いていない）。
 */
export function visitNotPickedText(d: TaskDetail, conditions: VisitConditions, outcome: string | null, endEnrollment: 'end' | 'keep' | null): string | null {
  if (d.kind !== VISIT_KIND || outcome === 'appointment_booked') return null
  const scene = visitScene(d, conditions)
  if (scene === 'ended') return `台帳の登録を終えているので、${NOT_PICKED}`
  if (outcome === 'transferred' && endEnrollment !== 'keep') return `台帳の登録も${endEnrollment === 'end' ? '終えるので' : '終えると'}、${NOT_PICKED}`
  switch (scene) {
    case 'off':
      return `受診中断の条件をいまは1つも使っていないので、${NOT_PICKED}`
    case 'settingUnreadable':
      return `受診中断の条件の設定が読めないので、${NOT_PICKED}`
    case 'sourceState':
      return `${stateText(d)}のため、${NOT_PICKED}`
    case 'unreadable':
      return `この患者の記録をいまは読めないので、${NOT_PICKED}`
    default:
      return null
  }
}
