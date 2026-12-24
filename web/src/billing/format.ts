// 会計連携の画面（画面B。docs/specs/visit-flow.md 14.8節）の文字の決め方。状態ごとの文と操作の表を、画面から切り離して試験できるようにする。
import { isBeforeExaminationFinished, type DifferentItem, type EncounterDetail } from '../reception/api'
import { formatTime } from '../reception/format'
import type { Attempt, BillingState, VisitLink } from './api'
import type { Amount } from './settlementApi'

/** 台帳の結果の文字（14.8節の 3）。 */
export function outcomeLabel(a: Pick<Attempt, 'outcome'>): string {
  switch (a.outcome) {
    case 'accepted':
      return '受理'
    case 'accepted_with_warning':
      return '警告つき受理'
    case 'partial':
      return '一部だけ登録'
    case 'rejected':
      return '拒否（業務のエラー）'
    case 'auth_failure':
      return '拒否（認証の失敗）'
    case 'other_terminal_in_use':
      return '拒否（他端末使用中）'
    case 'not_delivered':
      return '届かなかった'
    case 'unknown':
      return '不明（時間切れなど）'
    case 'found':
      return '見つかった'
    case 'found_different':
      return '内容が違う（相違）'
    case 'not_found':
      return '見つからなかった'
    case null:
      return '結果待ち'
  }
}

/** 次にする操作（状態ごとに一つ。14.8節の表）。 */
export type Action = 'send' | 'resend' | 'inquire' | 'reload'

export type Guide = {
  text: string | null
  attention: boolean
  action: Action | null
  actionDisabled: boolean
  /** 主な操作の右に、間を空けて置く2つ目の操作（相違の［送り直しの内容を確かめる…］。billing-link-m3-ui.md 6.2）。 */
  secondary?: Action
}

const differentLabels: Record<DifferentItem, string> = {
  physician: '担当医',
  department: '診療科',
  visit_time: '受付時刻',
  registered_at: '登録の時刻',
}

/** 14.8節の表：受付の状態・対応の有無・連携の状態から、出す文と操作を一つに決める。 */
export function guideOf(encounter: Pick<EncounterDetail, 'status'>, hasLink: boolean, state: BillingState, visitLink: VisitLink | null = null): Guide {
  if (encounter.status === 'cancelled') return { text: 'この受付は取り消されています。送れません。', attention: false, action: null, actionDisabled: false }
  // 不明で原因が encounter_already_linked（billing-link-m3-ui.md 6.2）：照会・送り直しでは片付かない。
  if (state.status === 'unknown' && state.unknownCause === 'encounter_already_linked') {
    return {
      text: '要対応：この受付は、既にレセコンの別の受付に結び付いています。今回の送信でレセコンに余分な受付ができています。レセコンでその受付を取り消してください。照会・送り直しはできません',
      attention: true,
      action: null,
      actionDisabled: false,
    }
  }
  // 結び付けの形（6.2）：来院は ZERO から送らない（送信の操作を出さない。409 visit-registration-not-used を画面で先に避ける）。
  if (state.mode === 'receipt_visit_link') {
    if (state.linked) {
      const who = visitLink === null ? '' : `（レセコンの受付 ${visitLink.externalVisitRef}、結び付け：${visitLink.linkedBy === null ? '自動（会計連携）' : visitLink.linkedBy.displayName ?? '（名前のない職員）'} ${formatTime(visitLink.linkedAt)}）`
      return { text: `レセコンの受付画面で受け付けた来院です${who}。来院は ZERO から送りません`, attention: false, action: null, actionDisabled: false }
    }
    const late = !isBeforeExaminationFinished(encounter.status)
    return {
      text: `${late ? '要対応：' : ''}この受付は、まだレセコンの受付に結び付いていません。結び付けるまで、診療行為・病名をレセコンへ送れません。行き先の列の［レセコンの受付］で、このレセコンの受付の行から結び付けてください`,
      attention: late,
      action: null,
      actionDisabled: false,
    }
  }
  if (isBeforeExaminationFinished(encounter.status)) {
    return { text: '診察が終わり、記録が確定してから送れます', attention: false, action: 'send', actionDisabled: true }
  }
  const last = state.lastAttempt
  switch (state.status) {
    case 'not_submitted':
      if (state.previousAttemptNotDelivered) {
        const why = last?.outcome === 'not_found' ? '照会で見つからなかった' : last?.outcome === 'not_delivered' ? 'つながらなかった' : 'つながらなかった／照会で見つからなかった'
        return { text: `要対応：前回の送信はレセコンに届きませんでした（${why}）。送り直せます`, attention: true, action: 'resend', actionDisabled: false }
      }
      if (!hasLink) return { text: '先にレセコンの患者番号を対応づけてください（上の1）', attention: false, action: 'send', actionDisabled: true }
      return { text: null, attention: false, action: 'send', actionDisabled: false }
    case 'sending':
      return {
        text: `送信しています（${last === null ? '' : `${formatTime(last.startedAt)} に開始`}）。少し待ってから［状態を読み直す］を押してください`,
        attention: false,
        action: 'reload',
        actionDisabled: false,
      }
    case 'accepted':
      // 「会計を進めて」と書かない：この時点では中途データが未送信のことがあり、すぐ下の節3が「レセコンに入れないで」と言うこともある（billing-link-m3-ui.md 14.2。HZ-171・HZ-106）。
      return {
        text: `レセコンが受け付けました（レセコンの受付：${state.externalVisitRef ?? '―'}）。`,
        attention: false,
        action: null,
        actionDisabled: false,
      }
    case 'accepted_with_warning':
      // 受理と同じ見た目にしない（billing-medical-data.md 6.5）。警告の符号を示し、レセコンで内容を確かめるよう示す。
      return {
        text: `要対応：レセコンが警告つきで受け付けました（符号 ${state.warningCode ?? '―'}、レセコンの受付：${state.externalVisitRef ?? '―'}）。レセコンで受付の内容を確かめてください`,
        attention: true,
        action: null,
        actionDisabled: false,
      }
    case 'partial':
      return { text: '要対応：レセコンに一部だけ登録されました。送り直さず、レセコンで残りを入れてください', attention: true, action: null, actionDisabled: false }
    case 'unknown':
      return {
        text:
          last?.mode === 'inquire'
            ? '要対応：照会でも分かりませんでした。少し待ってから、もう一度［照会する］を押してください。続くときは管理者に知らせてください'
            : '要対応：届いたかどうか分かりません（時間切れなど）。二重に登録しないよう、送り直す前に［照会する］を押してください',
        attention: true,
        action: 'inquire',
        actionDisabled: false,
      }
    case 'conflict':
      return {
        text:
          `要対応：レセコンに、この患者・この日・この診療科の受付がありますが、内容が違います（違う項目：${(state.differentItems ?? []).map((i) => differentLabels[i]).join('、')}）。` +
          'ZERO から送った受付かどうか分からないため、受理と扱っていません。レセコンの受付を確かめ、ZERO の内容に直したら［照会する］、' +
          '別の来院の受付ならレセコンで取り消してから送り直してください',
        attention: true,
        action: 'inquire',
        actionDisabled: false,
        secondary: 'resend',
      }
    case 'rejected':
      switch (state.rejectionCategory) {
        case 'auth_failure':
          return { text: '要対応：レセコンへの接続の設定（認証）に問題があります。管理者に知らせてください。直ったら送り直せます', attention: true, action: 'resend', actionDisabled: false }
        case 'other_terminal_in_use':
          return { text: '要対応：レセコンでこの患者を別の端末が開いています。閉じてもらってから送り直してください', attention: true, action: 'resend', actionDisabled: false }
        default: {
          // 患者番号のない受付（ORCA の受付の登録の K3。billing-medical-data.md 5.1・6.7）：レセコンに受付が残るので、消してから送り直すよう示す（HZ-106）。
          if (last?.errorCode === 'K3') {
            return {
              text: '要対応：レセコンが患者番号のない受付として扱いました（符号 K3）。レセコンに残った受付を削除し、患者番号の対応を確かめてから送り直してください',
              attention: true,
              action: 'resend',
              actionDisabled: false,
            }
          }
          const code = last?.errorCode ? `（符号 ${last.errorCode}）` : ''
          return { text: `要対応：レセコンが受け付けませんでした${code}。レセコンで患者・受付の内容を確かめてから、送り直してください`, attention: true, action: 'resend', actionDisabled: false }
        }
      }
  }
}


const yen = new Intl.NumberFormat('ja-JP')

/**
 * 会計の結果の金額の表示（billing-link-m3.md 14.9）。取得できなかったときは 0 円と出さず「取得できなかった」と出す（REQ-510 の3、HZ-130）。
 * 値は受け取ったまま出し、足し合わせない。負の未収はレセコンの過入金（14.5）。
 */
export function amountText(a: Amount, kind: 'billed' | 'paid' | 'unpaid'): string {
  if (!a.obtained) return '取得できなかった'
  if (kind === 'unpaid' && a.yen < 0) return `${yen.format(a.yen)} 円（過入金）`
  return `${yen.format(a.yen)} 円`
}
