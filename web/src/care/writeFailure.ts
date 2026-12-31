// 書き込みの失敗の扱い（docs/specs/care-followup.md 12.8 の表）。入力を残すのは、作業の患者が送ったときに描いていた患者と同じだと分かっている応答だけ。
// patient-mismatch では入力を捨て、書式・ダイアログを閉じる（読み直した患者へ同じ入力を送れないようにする。REQ-204 の3、HZ-006）。
import type { Problem } from '../patients/api'
import type { CarePatient } from './api'
import { LAB_KIND } from './labFollowUp'
import { tokyoDateTime } from './text'

export type FailureHandling = {
  /** keep：入力を残す。close：書式・ダイアログを閉じる（同じ結果になっている）。discard：閉じて入力を捨てる。 */
  readonly action: 'keep' | 'close' | 'discard'
  readonly message: string
  readonly kind: 'error' | 'warning'
  /** 読み直すか。 */
  readonly reload: boolean
  /** 欄の近くに出す誤り（試みた日時）。 */
  readonly field?: 'attemptedAt'
  /** 閉じ方の選択だけを外す（outcome-not-allowed）。 */
  readonly clearOutcome?: boolean
  /** 記録できたか分からない（応答が届かない・サーバーの失敗）。同じ操作として送り直せば、二重には記録されない。 */
  readonly unclear?: boolean
  /** 次に送るときは、新しい clientRequestId にする（同じ番号で違う内容を送って断られた。12.8）。 */
  readonly newRequest?: boolean
}

function lastChangeText(body: Record<string, unknown>): string {
  const change = body.lastChange
  if (typeof change !== 'object' || change === null) return ''
  const c = change as Record<string, unknown>
  const at = typeof c.changedAt === 'string' ? tokyoDateTime(c.changedAt) : null
  if (c.isCurrentUser === true) return `（あなたが別の画面で${at === null ? '' : ` ${at} に`}変えました）`
  const who = typeof c.displayName === 'string' ? c.displayName : '別の職員'
  return `（${who} が${at === null ? '' : ` ${at} に`}変えました）`
}

/**
 * 応答の失敗を、表示と入力の扱いに直す。button は押し直すボタンの名前（「記録する」など）、patient は送ったときに描いていた患者、kind は作業の種類。
 */
export function describeFailure(problem: Problem, button: string, patient: CarePatient, kind: string): FailureHandling {
  const title = typeof problem.body.title === 'string' ? problem.body.title : '不明'
  const who = patient.readable && patient.name !== null ? `${patient.name}・患者ID ${patient.patientKey.value}` : `患者ID ${patient.patientKey.value}`
  switch (problem.type) {
    case 'patient-mismatch':
      return {
        action: 'discard',
        kind: 'error',
        reload: true,
        message: `画面の患者と作業の患者が一致しないため、記録しませんでした。入れた内容は、送ったときに画面に出ていた患者（${who}）についてのものなので、この作業には使いません。作業を開き直します。`,
      }
    case 'version-conflict':
      return {
        action: 'keep',
        kind: 'warning',
        reload: true,
        message: `この作業は、開いた後に変わりました（引継ぎ・閉じる など）${lastChangeText(problem.body)}。最新の内容を読み直しました。確かめてからもう一度押してください。`,
      }
    case 'task-closed':
      return { action: 'keep', kind: 'warning', reload: true, message: 'この作業はすでに閉じています。連絡を記録するには、開いている作業が要ります。読み直しました。' }
    case 'already-assignee':
      return { action: 'close', kind: 'warning', reload: true, message: 'この職員はすでにこの作業の担当です（ほかの職員がほぼ同時に割り当てたかもしれません）。最新の内容を読み直しました。' }
    case 'concurrent-write':
      return { action: 'keep', kind: 'warning', reload: true, message: 'ほかの記録と同時に送られたため、記録しませんでした。読み直しました。もう一度押してください。' }
    case 'already-retracted':
      return { action: 'close', kind: 'warning', reload: true, message: 'この記録には、すでに誤記の印が付いています。読み直しました。' }
    case 'not-an-attempt':
      return { action: 'close', kind: 'warning', reload: true, message: '誤記の印は、連絡の記録にだけ付けられます。読み直しました。' }
    case 'outcome-not-allowed':
      return {
        action: 'keep',
        kind: 'warning',
        reload: true,
        clearOutcome: true,
        message:
          kind === LAB_KIND
            ? 'この閉じ方は、いまの作業の状態では選べません（まだ結果のない指示がある、条件をいまは使っていない、台帳の登録を終えている、連絡の記録がない、のどれか）。作業は閉じていません。読み直しました。'
            : 'この閉じ方は、いまの作業の状態では選べません。作業は閉じていません。読み直した内容を確かめて、閉じ方を選び直してください。',
      }
    case 'enrollment-version-conflict':
      return {
        action: 'keep',
        kind: 'warning',
        reload: true,
        message: '台帳の登録が、開いた後に変わりました（主担当の変更など）。作業も台帳も変えていません。読み直したので、確かめてからもう一度押してください。',
      }
    case 'enrollment-not-active':
      return { action: 'keep', kind: 'warning', reload: true, message: '台帳の登録は、すでに終わっています。作業は閉じていません。読み直しました。' }
    case 'client-request-id-reused':
      return {
        action: 'keep',
        kind: 'error',
        reload: true,
        newRequest: true,
        message: `前に送った内容と違うため、記録しませんでした。前に送った分は記録されていることがあります。読み直した連絡の記録と内容を確かめて、もう一度［${button}］を押してください。`,
      }
    case 'invalid-assignee':
      return { action: 'keep', kind: 'warning', reload: true, message: '選んだ職員は、いまは作業を扱えません。別の職員を選んでください。' }
    case 'attempted-at-in-future':
      return { action: 'keep', kind: 'error', reload: false, field: 'attemptedAt', message: '未来の日時は入れられません。' }
    case 'appointment-not-for-patient':
    case 'appointment-not-bookable':
      return { action: 'keep', kind: 'warning', reload: true, message: '選んだ予約は、この患者の今日以後の予約として確かめられませんでした。作業は閉じていません。予定を読み直しました。' }
    case 'care-source-unavailable':
      return {
        action: 'keep',
        kind: 'warning',
        reload: false,
        message: '連携元を読めないため、予約を確かめられません。作業は閉じていません。予約ありで閉じるのは連携元が読めるときです。急ぐときは、その他とメモで閉じることもできます。',
      }
    case 'patient-identity-unconfirmed':
      return {
        action: 'keep',
        kind: 'warning',
        reload: true,
        message: '連携元の患者が、台帳に登録したときの本人と確かめられないため、予約を結び付けられません。作業は閉じていません。連携元で患者を確かめてください（「その他」で閉じることはできます）。',
      }
    default:
      break
  }
  if (problem.status >= 500)
    return { action: 'keep', kind: 'error', reload: false, unclear: true, message: `記録できませんでした。入力は残っています。通信を確かめて、もう一度［${button}］を押してください。` }
  if (problem.status === 400) {
    const fields = Object.values(problem.errors)
    return { action: 'keep', kind: 'error', reload: false, message: `記録しませんでした（入力を確かめてください${fields.length > 0 ? `：${fields.join('・')}` : ''}）。` }
  }
  return { action: 'keep', kind: 'error', reload: true, message: `記録しませんでした（理由：${title}）。読み直しました。` }
}

export function networkFailure(button: string): FailureHandling {
  return { action: 'keep', kind: 'error', reload: false, unclear: true, message: `記録できませんでした。入力は残っています。通信を確かめて、もう一度［${button}］を押してください。` }
}
