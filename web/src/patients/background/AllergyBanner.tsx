// 帯2のアレルギーの表示（docs/specs/patient-background.md 13.3節）。患者を開いている間は常に出す（「ないときは出さない」にしない）。
// 「なし（確認済み）」と読める文は overall が none_confirmed のときだけ。見える範囲が一部の職種では、見えた分類の名前を頭に置く（REQ-205 の13、HZ-401）。
// 読み込み中・読み込めなかった・3分を超えて読み直せていないときは、前の内容・「未確認」・空を出さない（REQ-205 の10）。
import type { PatientId } from '../api'
import { formatPatientNumber } from '../format'
import { type Allergies } from './api'
import { names, summaryText } from './text'
import { hhmm, type ReadView } from './useBackgroundRead'

/** 相手の印の範囲の言い方（範囲の外を「ない」と読ませない。13.3節）。 */
function scopeWord(a: Allergies): string {
  if (a.hiddenCategories.length === 0) return 'アレルギー'
  return a.visibleCategories.length === 1 ? `${names(a.visibleCategories)}アレルギー` : `${names(a.visibleCategories)}のアレルギー`
}

type Props = {
  view: ReadView<Allergies>
  /** 応答全体が読めなかったときに「読み込めなかった」を出す相手（詳細の identityLinks）。 */
  linkedFromDetail: readonly { readonly patientId: PatientId; readonly patientNumber: string }[]
  changedAt: string | null
  onDismissChanged: () => void
  onOpenSection: () => void
  onReread: () => void
}

export function AllergyBanner({ view, linkedFromDetail, changedAt, onDismissChanged, onOpenSection, onReread }: Props) {
  if (view.phase === 'off') return null
  if (view.phase === 'loading') {
    return (
      <div className="allergy-banner">
        <span className="allergy-banner-text">アレルギー：読み込んでいます…</span>
      </div>
    )
  }
  if (view.phase === 'failed' || view.phase === 'stale') {
    return (
      <div className="allergy-banner allergy-banner-error" role="alert">
        <span className="allergy-banner-text">
          {view.phase === 'stale' ? `アレルギー：読み直せていません（最後に読めたのは ${hhmm(view.lastReadAt)}）` : 'アレルギー：読み込めなかった（記録がないのではない）'}
        </span>
        <button type="button" onClick={onReread}>
          読み直す
        </button>
        {linkedFromDetail.map((l) => (
          <span key={l.patientId} className="allergy-banner-partner allergy-banner-partner-error">
            相手（患者ID {formatPatientNumber(l.patientNumber)}）のアレルギーを読み込めなかった
          </span>
        ))}
      </div>
    )
  }
  const a = view.data
  const text = summaryText(a)
  const look = a.summary.overall === 'present' ? ' allergy-banner-present' : a.summary.overall === 'unconfirmed' ? ' allergy-banner-unconfirmed' : ''
  const marked = a.linkedPatients.filter((l) => l.allergyInVisibleScope !== 'not_present')
  return (
    <div className="allergy-banner">
      <button type="button" className={`allergy-banner-text allergy-banner-button${look}`} onClick={onOpenSection}>
        {text}
      </button>
      <span className="allergy-banner-time">（{hhmm(view.readAt)} 時点）</span>
      {marked.slice(0, 2).map((l) =>
        l.allergyInVisibleScope === 'present' ? (
          <span key={l.patientId} className="allergy-banner-partner">
            相手（患者ID {formatPatientNumber(l.patientNumber)}）に{scopeWord(a)}の記録あり
          </span>
        ) : (
          <span key={l.patientId} className="allergy-banner-partner allergy-banner-partner-error">
            相手（患者ID {formatPatientNumber(l.patientNumber)}）のアレルギーを読み込めなかった
          </span>
        ),
      )}
      {marked.length > 2 && (
        <span className="allergy-banner-partner">
          ほか {marked.length - 2} 人（アレルギーの記録あり {marked.slice(2).filter((l) => l.allergyInVisibleScope === 'present').length} 人）
        </span>
      )}
      {changedAt !== null && (
        <span role="status" className="allergy-banner-changed">
          アレルギーの記録が変わりました（{changedAt}）
          <button type="button" className="link-button" onClick={onDismissChanged}>
            閉じる
          </button>
        </span>
      )}
    </div>
  )
}
