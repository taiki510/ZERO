// 会計連携の画面（画面B。docs/specs/visit-flow.md 14.8節）の文字の決め方。状態ごとの文と操作の表を、画面から切り離して試験できるようにする。
import type { EncounterDetail } from '../reception/api'
import { formatTime } from '../reception/format'
import type { Attempt, BillingState } from './api'

/** 台帳の結果の文字（14.8節の 3）。 */
export function outcomeLabel(a: Pick<Attempt, 'outcome'>): string {
  switch (a.outcome) {
    case 'accepted':
      return '受理'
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
    case 'not_found':
      return '見つからなかった'
    case null:
      return '結果待ち'
  }
}

/** 次にする操作（状態ごとに一つ。14.8節の表）。 */
export type Action = 'send' | 'resend' | 'inquire' | 'reload'

export type Guide = { text: string | null; attention: boolean; action: Action | null; actionDisabled: boolean }

/** 14.8節の表：受付の状態・対応の有無・連携の状態から、出す文と操作を一つに決める。 */
export function guideOf(encounter: Pick<EncounterDetail, 'status'>, hasLink: boolean, state: BillingState): Guide {
  if (encounter.status === 'cancelled') return { text: 'この受付は取り消されています。送れません。', attention: false, action: null, actionDisabled: false }
  if (encounter.status === 'accepted' || encounter.status === 'in_examination') {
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
      return {
        text: `レセコンが受け付けました（レセコンの受付：${state.externalVisitRef ?? '―'}）。レセコンで会計を進めてください`,
        attention: false,
        action: null,
        actionDisabled: false,
      }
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
    case 'rejected':
      switch (state.rejectionCategory) {
        case 'auth_failure':
          return { text: '要対応：レセコンへの接続の設定（認証）に問題があります。管理者に知らせてください。直ったら送り直せます', attention: true, action: 'resend', actionDisabled: false }
        case 'other_terminal_in_use':
          return { text: '要対応：レセコンでこの患者を別の端末が開いています。閉じてもらってから送り直してください', attention: true, action: 'resend', actionDisabled: false }
        default: {
          const code = last?.errorCode ? `（符号 ${last.errorCode}）` : ''
          return { text: `要対応：レセコンが受け付けませんでした${code}。レセコンで患者・受付の内容を確かめてから、送り直してください`, attention: true, action: 'resend', actionDisabled: false }
        }
      }
  }
}

