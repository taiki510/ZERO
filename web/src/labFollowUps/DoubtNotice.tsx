// 結果への対応（LF2）の、同じ検体かもしれない別の結果の取消の注意（docs/specs/lab-result-followups.md 13.6。HZ-572）。
// - 担当（看護師・医事職員）と、読むだけの管理栄養士には、伝える前・伝えた後に医師に確かめることを、次の行動1つで書く。医師には、確かめる道・取り消す道・残す道を書く。
// - 強さは、ふつうの注意。採り直した正しい検体にも出るので、「検体の取り違えの疑い」（伝えないでください）の太い破線と形を分ける。
// - 取り消された別の結果のこと（採取日・受付番号・理由・職員）と、確かめた医師は、応答になく、書かない。
import { Button, formatDateTime, Notice } from '../ui'
import type { FollowUpDetail } from './api'
import styles from './LabFollowUpDetail.module.css'
import type { SpecimenDoubt } from './specimenDoubt'

/** 伝えたことの文（つながっただけで、まだ対応済みにしていない指示も含む）。 */
function toldLine(f: FollowUpDetail): string {
  const at = f.toldAt !== null ? `${formatDateTime(f.toldAt).slice(5)} に` : ''
  switch (f.toldMethod) {
    case 'phone':
      return `この結果は、${at}電話で伝えています。`
    case 'letter':
      return `この結果は、${at}手紙で伝えています。`
    case 'in_person':
      return `この結果は、${at}来院時に直接伝えています。`
    case 'explained_at_visit':
      return `この結果は、${f.toldAt !== null ? `${formatDateTime(f.toldAt).slice(5)} の` : ''}受診時に説明しています。`
    default:
      return `この結果は、${at}伝えています。`
  }
}

/** 指示した医師を氏名で名指しする（その医師には、取消の知らせが必ず出ている。6.6b の5）。 */
const instructorOf = (f: FollowUpDetail) => (f.instructedBy?.displayName != null ? `指示した医師（${f.instructedBy.displayName}）` : '指示した医師')

/** 担当の次の行動。上から最初に当たる1つ。取り違えの疑いもある指示では、すぐ上の知らせが「伝えないでください」と言っているので出さない。 */
function staffAction(f: FollowUpDetail, doubt: SpecimenDoubt): string | null {
  if (f.blockedCorrection?.identitySuspect === true) return null
  if (f.toldPatient === true)
    return doubt.confirmedByPhysician
      ? `${toldLine(f)}伝え直しについて医師から聞いていなければ、${instructorOf(f)}に確かめてください。`
      : `${toldLine(f)}伝え直しが要るかを、${instructorOf(f)}に確かめてください。`
  if (f.state === 'withdrawn') return 'この指示は取り下げられています。連絡は続けません。'
  return `連絡の前に、伝えてよいかを、${instructorOf(f)}に確かめてください。`
}

type Props = {
  followUp: FollowUpDetail
  doubt: SpecimenDoubt
  /** 取消の知らせを確かめたと記録できる職種か（医師）。 */
  physician: boolean
  rereading: boolean
  /** 読み直す。渡す要素は、押したボタン（読み直した後のフォーカスの行き先）。 */
  onReread: (pressed: HTMLElement) => void
}

export function DoubtNotice({ followUp: f, doubt, physician, rereading, onReread }: Props) {
  const open = f.state === 'pending' || f.state === 'unreached'
  const told = f.toldPatient === true
  const action = physician ? null : staffAction(f, doubt)
  if (doubt.confirmedByPhysician)
    return (
      <Notice kind="warning">
        <div className={styles.doubt}>
          <span>
            <strong>同じ検体かもしれない別の結果が、この患者から取り消されています。</strong>
            医師が取消の知らせを確かめたと記録していますが、この患者のものと決まったわけではありません。
            {physician && `${told ? '' : '伝える前に'}［この報告の結果を開く］で確かめ、この患者のものでなければ、［結び付けを確かめる］から取り消してください。`}
          </span>
          {physician && told && <span>{toldLine(f)}伝え直しが要るかを判断してください。</span>}
          {action !== null && <span>{action}</span>}
        </div>
      </Notice>
    )
  return (
    <Notice kind="warning">
      <div className={styles.doubt}>
        <span>
          <strong>この結果がこの患者のものかを、医師がまだ確かめていません。</strong>
          同じ検体かもしれない別の結果が、この患者から取り消されました。採り直した正しい検体のこともあります。
          {physician && '［この報告の結果を開く］で確かめてください。'}
        </span>
        {physician ? (
          <>
            {told && <span>{toldLine(f)}伝え直しが要るかを判断してください。</span>}
            <ul className={styles.values}>
              <li>この患者のもの：「未確認の結果」の［知らせ］で、取消の知らせを確かめたと記録します。</li>
              <li>この患者のものでない：開いた画面の［結び付けを確かめる］から取り消します。</li>
              <li>まだ判断できない：記録も取り下げもせずに残します。対応済みにはできないままです。</li>
            </ul>
          </>
        ) : (
          <span>
            {action}
            医師の「未確認の結果」の［知らせ］に、この取消が出ています。医師が記録したら、［読み直す］を押してください。
          </span>
        )}
        {/* 読み込み中も押せなくしない（押したボタンからフォーカスが落ちる。後から頼んだ読みだけが当たる） */}
        <div className={styles.doubtActs}>
          <span className={styles.row}>
            <Button variant="quiet" onClick={(e) => onReread(e.currentTarget)}>読み直す</Button>
            {rereading && '読み込んでいます…'}
          </span>
          {/* 知らせが出るのは、この結果に関わった医師だけ。ほかの医師が行き止まりにならない道（頼む・指示し直す）を、開いて読む形で置く */}
          {physician && (
            <details>
              <summary>知らせが出ていないとき</summary>
              <div>
                知らせが出るのは、この結果を確認した医師と、対応を指示した医師です。出ていなければ、{instructorOf(f)}に頼んでください。頼めないときは、結果を確かめたうえで、
                {open ? 'この指示を取り下げ、検査結果の画面の［対応を指示する］で指示し直してください。' : '検査結果の画面の［対応を指示する］で指示してください。'}
                あなたにも知らせが出ます。
              </div>
            </details>
          )}
        </div>
      </div>
    </Notice>
  )
}
