// 処方箋の印字の型（様式第二号を A5 縦に。docs/specs/prescription-slips.md 17.7。見本 design/mocks/ps-slip.html）。
// 紙に刷る中身・印刷の前の見本・控えを、同じ部品で描く。値はサーバーが作った文字（preview・document）のまま出し、書き換え・省略・計算をしない
// （患者番号だけは、ほかの画面と同じ7桁の形で並べる。写しの値は変えない）。
import { formatPatientNumber, sexLabels } from '../patients/format'
import type { SlipContent, SlipPageContent } from './slipsApi'
import { relationshipText } from './slipText'
import styles from './SlipPaper.module.css'

/** 1枚の処方箋（A5）。slipLabel が null なら、発行の番号がまだ決まっていない見本。 */
export function SlipPaper({ content, slipLabel }: { content: SlipContent; slipLabel: string | null }) {
  return (
    <>
      {content.pages.map((page) => (
        <Sheet key={page.pageNumber} content={content} page={page} slipLabel={slipLabel} />
      ))}
    </>
  )
}

/** 様式の男女の欄。様式にない値（その他・不明）は、画面と同じ言葉で出す（黙って空にしない）。 */
const sexText = (sex: string): string => (sexLabels as Record<string, string>)[sex] ?? `不明（${sex}）`

function Sheet({ content, page, slipLabel }: { content: SlipContent; page: SlipPageContent; slipLabel: string | null }) {
  const { patient, facility, prescriber, reissue } = content
  const main = content.insurance.main
  const [first, second] = content.insurance.publicExpenses
  const last = page.pageNumber === page.pageCount
  const remarks = [...(reissue !== null ? [reissue.remark] : []), ...content.remarks]
  return (
    <div className={styles.sheet} data-slip-sheet>
      {reissue !== null && <div className={styles.reissue}>{reissue.headline}</div>}
      <div className={styles.title}>
        処方箋
        <span className={styles.titleNote}>（この処方箋は、どの保険薬局でも有効です。）</span>
      </div>
      <table>
        <colgroup>
          <col className={styles.c22} />
          <col />
          <col className={styles.c26} />
          <col />
        </colgroup>
        <tbody>
          <tr>
            <th scope="row">公費負担者番号</th>
            <td className={styles.mono}>{first?.payerNumber}</td>
            <th scope="row">保険者番号</th>
            <td className={styles.mono}>{main?.insurerNumber}</td>
          </tr>
          <tr>
            <th scope="row">公費負担医療の受給者番号</th>
            <td className={styles.mono}>{first?.recipientNumber}</td>
            <th scope="row">被保険者証・被保険者手帳の記号・番号</th>
            <td className={styles.mono}>{main !== null && `${[main.symbol, main.number].filter((v) => v !== null).join('・')}${main.branch !== null ? `（枝番）${main.branch}` : ''}`}</td>
          </tr>
        </tbody>
      </table>
      <table>
        <colgroup>
          <col className={styles.c9} />
          <col />
          <col className={styles.c22} />
          <col />
        </colgroup>
        <tbody>
          <tr>
            <th scope="row" rowSpan={3}>
              患者
            </th>
            <td>
              <span className={styles.patientName}>{patient.name}</span>
            </td>
            <th scope="row">保険医療機関の所在地及び名称</th>
            <td>
              {facility.address}　{facility.name}
            </td>
          </tr>
          <tr>
            <td>
              {patient.birthDateText}（{patient.ageText}）　{sexText(patient.sex)}
            </td>
            <th scope="row">電話番号</th>
            <td className={styles.mono}>{facility.phone}</td>
          </tr>
          <tr>
            <td>区分：{relationshipText(patient.relationship)}</td>
            <th scope="row">保険医氏名</th>
            <td className={styles.prescriber}>
              {prescriber.name}
              {prescriber.signatureMode === 'seal' && <span className={styles.seal}>印</span>}
            </td>
          </tr>
          <tr>
            <th colSpan={2}>
              都道府県番号 <span className={styles.mono}>{facility.prefectureCode}</span>　点数表番号 <span className={styles.mono}>{facility.scoreTableCode}</span>　医療機関コード{' '}
              <span className={styles.mono}>{facility.institutionCode}</span>
            </th>
            <th scope="row">交付年月日</th>
            <td>{content.slipDateText}</td>
          </tr>
          <tr>
            {/* 使用期間の欄は空のまま刷る（特に記載のある場合だけ使う欄。6節） */}
            <th colSpan={2}>処方箋の使用期間</th>
            <td colSpan={2} className={styles.tiny}>
              特に記載のある場合を除き、交付の日を含めて4日以内に保険薬局に提出すること。
            </td>
          </tr>
        </tbody>
      </table>
      <div className={styles.area}>
        <div className={styles.flags}>変更不可（医療上必要）・患者希望　　処方</div>
        {page.pageNumber > 1 && <div className={styles.continued}>（前の紙からの続き）</div>}
        {page.lines.map((l) => (
          <div key={l.lineNo} className={styles.line}>
            <div className={styles.row1}>
              <span>
                {l.lineNo}) {l.drugName}
              </span>
              <span className={styles.quantity}>
                {l.quantityLabel} {l.quantityText}
              </span>
            </div>
            <div className={styles.rowRest}>{l.directionsText}</div>
            {l.noteText !== null && <div className={styles.rowRest}>留意事項：{l.noteText}</div>}
          </div>
        ))}
        {last ? (
          <div className={styles.blank}>
            <svg viewBox="0 0 100 100" preserveAspectRatio="none" aria-hidden="true">
              <line x1="0" y1="100" x2="100" y2="0" />
            </svg>
            <span>以下余白</span>
          </div>
        ) : (
          <div className={styles.next}>（次の紙に続く）</div>
        )}
        <div className={styles.flagsEnd}>リフィル可（　）回</div>
      </div>
      <table>
        <colgroup>
          <col className={styles.c12} />
          <col />
        </colgroup>
        <tbody>
          <tr>
            <th scope="row">備考</th>
            <td>
              {remarks.map((r, i) => (
                <div key={i}>{r}</div>
              ))}
            </td>
          </tr>
          <tr>
            <th scope="row">保険医署名</th>
            <td className={styles.h5} />
          </tr>
          <tr>
            <th scope="row">調剤済年月日</th>
            <td className={styles.tiny}>保険薬局の所在地及び名称・保険薬剤師氏名</td>
          </tr>
          <tr>
            <th scope="row">第2公費</th>
            <td>
              公費負担者番号（{second === undefined ? '　' : <span className={styles.mono}>{second.payerNumber}</span>}）　受給者番号（
              {second === undefined ? '　' : <span className={styles.mono}>{second.recipientNumber}</span>}）
            </td>
          </tr>
        </tbody>
      </table>
      <div className={styles.margin}>
        <span>
          患者番号 <span className={styles.mono}>{formatPatientNumber(patient.patientNumber)}</span>
        </span>
        <span>{slipLabel === null ? '発行の番号（発行のときに決まる）' : <>発行の番号 <span className={styles.mono}>{slipLabel}</span></>}</span>
        <span className={styles.spacer} />
        <span>
          {page.pageCount}枚中{page.pageNumber}枚目
        </span>
      </div>
    </div>
  )
}
