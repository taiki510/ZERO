// 中途データの内容の表（docs/specs/billing-link-m3-ui.md 14.3）と、送らない検査の枠・栄養指導の依頼の知らせ。画面B の節3 と送る窓の両方で使う。
// 処方・病名・検査（当日）・栄養指導の4つの組を1つの表に並べる。0件の組も「なし」と出し、行を省かない・畳まない（送り漏れに気づけるように。HZ-168）。
// 送る明細に入らない行（請求用コードのない検査・薬、量に直せない処方、書きかけの栄養指導の記録）も、止まる理由の行から足す。
// 栄養指導の記録の中身・請求用コードの値・記録を開く操作は出さない（REQ-701、HZ-169）。量は受け取った値をそのまま出し、画面で計算しない。
import type { ReactNode } from 'react'
import { outcomeLabels } from '../diseases/format'
import { timingLabels } from '../prescriptions/api'
import { Mark, Notice, StateLabel, formatDate, formatDateTime, formatQuantity } from '../ui'
import type { MedicalDataPreview, PreviewDisease, PreviewDrug, PreviewNutrition } from './medicalData'
import styles from './MedicalData.module.css'

type Row = { readonly key: string; readonly name: string | null; readonly detail: ReactNode }
type Group = { readonly label: string; readonly count: string; readonly rows: readonly Row[]; readonly foot?: string }

const conversionLabels: Record<string, string> = { daily_from_once: '1回量から1日量に直した', product_from_ingredient: '成分量から製剤量に直した' }

/** 量の行：量／用法（1日の回数）／日数（回数）。 */
function drugText(d: PreviewDrug): string {
  const per = d.per === 'daily' ? '1日 ' : d.per === 'once' ? '1回 ' : ''
  const amount =
    d.mode === 'uniform'
      ? `${per}${formatQuantity(d.amount ?? '', d.unit)}${per === '' ? '（1回量か1日量かを読めません）' : ''}`
      : `1回 ${d.timings.map((t) => `${(timingLabels as Record<string, string>)[t.timing] ?? `時点を読めません（${t.timing}）`}${formatQuantity(t.amount, d.unit)}`).join('・')}`
  const usage = d.usageName ?? (d.timesPerDay === null ? null : `1日${d.timesPerDay}回`)
  const duration = d.durationKind === 'days' ? `${d.durationValue}日分` : d.durationKind === 'times' ? `${d.durationValue}回分` : `${d.durationValue}（日数か回数かを読めません）`
  return [amount, usage, duration].filter((t) => t !== null).join('　')
}

function drugDetail(d: PreviewDrug): ReactNode {
  return (
    <>
      {drugText(d)}
      {d.conversions.length > 0 && <span className={styles.sub}>{`　${d.conversions.map((c) => conversionLabels[c] ?? '送る量に直した').join('・')}`}</span>}
    </>
  )
}

function diseaseDetail(d: PreviewDisease): ReactNode {
  const outcome = d.outcome === 'none' ? null : `転帰 ${(outcomeLabels as Record<string, string>)[d.outcome] ?? `読めません（${d.outcome}）`}${d.outcomeOn === null ? '' : ` ${formatDate(d.outcomeOn)}`}`
  return (
    <>
      <span className={styles.marks}>
        {d.primary && <Mark kind="neutral">主病</Mark>}
        {d.suspected && <Mark kind="neutral">疑い</Mark>}
        {!d.coded && <Mark kind="caution">マスタにない病名</Mark>}
        <span>{[d.startedOn === null ? '開始日なし' : `開始 ${formatDate(d.startedOn)}`, outcome].filter((t) => t !== null).join('　')}</span>
      </span>
      {d.corrected && <div>訂正した病名です。前の病名がレセコンに残っていれば、レセコンで直してください。</div>}
    </>
  )
}

const destinationText = (destination: string): string => (destination === 'outside' ? '外注' : destination === 'inside' ? '院内' : '外注か院内かを読めません')

function nutritionName(n: PreviewNutrition): string {
  const form = n.form === 'individual' ? '個別' : n.form === 'group' ? '集団' : '個別か集団かを読めません'
  return `${formatDateTime(n.guidedAt)}　${n.minutes}分　${form}`
}

function nutritionDetail(n: PreviewNutrition): ReactNode {
  return (
    <span className={styles.marks}>
      <span>{`${n.requested ? '依頼あり' : '依頼なし'}　記録した職員 ${n.recordedByName ?? '名前を読めません'}`}</span>
      {n.versionNumber >= 2 && <StateLabel kind="corrected">{`訂正あり（第${n.versionNumber}版）`}</StateLabel>}
    </span>
  )
}

const askDoctor = '量・用法・日数は、医師に確かめてください。'

function groupsOf(p: MedicalDataPreview): readonly Group[] {
  // ask：この行を手で入れるとき、画面に出ていない値をどう確かめるか（医事職員は処方の画面を読めない。14.3。#822）
  const missing = (code: string, mark: string, ask?: string): Row[] =>
    p.blockers.filter((b) => b.code === code).flatMap((b) => b.names.map((name, i) => ({ key: `${code}-${i}`, name, detail: <><Mark kind="caution">{mark}</Mark>{ask !== undefined && <span className={styles.ask}>{ask}</span>}</> })))
  const drugs = [
    ...p.drugs.map((d) => ({ key: d.key, name: d.name, detail: drugDetail(d) })),
    ...missing('drug-claim-code-missing', '請求用コードなし', askDoctor),
    ...missing('dose-not-convertible', '量を変換できない', askDoctor),
  ]
  const labs = [...p.labs.map((l) => ({ key: l.key, name: l.name, detail: destinationText(l.destination) })), ...missing('lab-claim-code-missing', '請求用コードなし')]
  const drafts = p.blockers.filter((b) => b.code === 'open-nutrition-record-drafts').reduce((n, b) => n + b.count, 0)
  const nutrition: Row[] = [
    ...p.nutrition.map((n) => ({ key: n.key, name: nutritionName(n), detail: nutritionDetail(n) })),
    // 「なし」とだけ出すと、書きかけの記録があることに表から気づけない（HZ-170）
    ...(drafts > 0 ? [{ key: 'drafts', name: null, detail: <Mark kind="caution">{`確定していない記録 ${drafts}件`}</Mark> }] : []),
  ]
  return [
    { label: '処方', count: `${drugs.length}行`, rows: drugs },
    { label: '病名', count: `${p.diseases.length}件`, rows: p.diseases.map((d) => ({ key: d.key, name: d.name, detail: diseaseDetail(d) })) },
    { label: '検査（当日）', count: `${labs.length}件`, rows: labs },
    {
      label: '栄養指導',
      count: `${p.nutrition.length}件`,
      rows: nutrition,
      foot: p.nutrition.length > 0 ? '行った事実だけを送ります。算定の項目は、レセコンで選んでください。' : undefined,
    },
  ]
}

/** 内容の表。見出し（送る内容・この受付の内容・今の ZERO の内容）は呼ぶ側が置き、表の名前（caption）にも入れる。 */
export function MedicalDataTable({ preview, caption }: { preview: MedicalDataPreview; caption: string }) {
  return (
    <table className={styles.items}>
      <caption className="visually-hidden">{caption}</caption>
      {groupsOf(preview).map((g) => {
        const head = (
          <th className={styles.group} scope="rowgroup" rowSpan={Math.max(1, g.rows.length) + (g.foot === undefined ? 0 : 1)}>
            {g.label}
            <small className={styles.groupCount}>{g.count}</small>
          </th>
        )
        return (
          <tbody key={g.label}>
            {g.rows.length === 0 ? (
              <tr>
                {head}
                <td colSpan={2}>なし</td>
              </tr>
            ) : (
              g.rows.map((r, i) => (
                <tr key={r.key}>
                  {i === 0 && head}
                  {r.name !== null && <td className={styles.name}>{r.name}</td>}
                  <td colSpan={r.name === null ? 2 : 1}>{r.detail}</td>
                </tr>
              ))
            )}
            {g.foot !== undefined && (
              <tr>
                <td colSpan={2} className={styles.sub}>
                  {g.foot}
                </td>
              </tr>
            )}
          </tbody>
        )
      })}
    </table>
  )
}

/** 送らない検査を、今レセコンに入れてよいか（hold：まだ、after：中途データが受理された後に、now：今）。 */
export type LabEntry = 'hold' | 'after' | 'now'

const labEntryTexts: Record<LabEntry, string> = {
  hold: 'この受付で採った検査も、まだレセコンに入れないでください。',
  after: 'この受付で採った検査だけ、中途データが受理された後に、レセコンで入れてください。',
  now: 'この受付で採った検査だけ、レセコンで入れてください。',
}

/** ZERO から送らない検査（前の受付で出て、この受付に当たる指示。14.3）。表に混ぜると送る行と読むので、別の枠で置く。注意の形にしない（採っていない検査まで入れさせない。HZ-167）。
 * hold は、同じ画面が「レセコンに入れないで」と言っているときと、送信・削除の結果が分からない間。枠だけが「入れてください」と促すと、別の患者の会計に入る（HZ-106）か、
 * 確定前の分が漏れる（HZ-168・HZ-170）か、手で入れた分を照会が ZERO の送信と読む（HZ-107）。
 * after は、中途データを送れて、受理の見込みがあるとき（mayBeAccepted ほか。14.3。#822）：先に手で入れると送信が止まるので、順番を書く。ほかは now。
 * 渡し忘れると入れさせる側に倒れるので、省けない形にする。 */
export function LabsNotSent({ preview, entry }: { preview: MedicalDataPreview; entry: LabEntry }) {
  if (preview.labsNotSent.length === 0) return null
  return (
    <div className={styles.notSent} role="group" aria-label="ZERO から送らない検査">
      <h4>ZERO から送らない検査（前の受付の指示）</h4>
      <p>
        {labEntryTexts[entry]}
        採ったかどうかは、看護師に確かめてください。
      </p>
      {preview.labsNotSent.map((o) => (
        <p key={o.key}>
          {`${formatDate(o.orderedOn)} の指示（${o.orderedByName ?? '名前を読めません'}）：`}
          <strong>{o.testNames.join('、')}</strong>
        </p>
      ))}
    </div>
  )
}

/** 記録がまだない栄養指導の依頼の知らせ（お知らせの形。送信は止めない）。文は medicalData.ts の requestsText。 */
export function RequestsNotice({ text }: { text: string | null }) {
  return text === null ? null : <Notice kind="info">{text}</Notice>
}
