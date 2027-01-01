// 追記の中身の表示（#548・#658。docs/specs/record-addenda.md 9節、record-quotations.md 14.7）。
import type { ReactNode } from 'react'
import parts from './recordParts.module.css'
import styles from './addenda.module.css'
import { soapFields, soapLabels, soapText, type Soap } from './api'

/**
 * 追記の、中身のある欄だけ（追記の多くは1欄。空の欄は出さない）。
 * quotations：O の文の後に出す引用。O の文が空でも、引用があれば O の見出しと並びを出す（引用だけが黙って落ちない）。
 * base：訂正の確定の窓で、今の版。違う欄に「（変更あり）」を付け、空にした欄は省かず「（空）」（引用があれば「（文はありません。引用した値だけです）」）と出す（消したことが分かる）。
 */
export function AddendumSoap({ soap, quotations = null, base }: { soap: Soap; quotations?: ReactNode; base?: Soap }) {
  return (
    <>
      {soapFields.map((f) => {
        const text = soap[f].trim() !== ''
        const emptied = !text && base !== undefined && base[f].trim() !== ''
        const quoted = f === 'objective' && quotations !== null
        if (!text && !emptied && !quoted) return null
        return (
          <div key={f}>
            <h6 className={styles.fieldTitle}>
              {soapLabels[f]}
              {base !== undefined && soap[f] !== base[f] && '（変更あり）'}
            </h6>
            {(text || emptied) && <p className={`${parts.text} soap-text`}>{soapText(soap[f], quoted)}</p>}
            {quoted && quotations}
          </div>
        )
      })}
    </>
  )
}
