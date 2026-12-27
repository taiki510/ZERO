// 記録の4欄を読むだけで出す部品（版の表示・取消した記録・印刷の窓で同じ形）。
import type { ReactNode } from 'react'
import { soapFields, soapLabels, type Soap, type SoapField } from './api'

/** 欄の名前は記録の種類で違う（栄養指導の記録は soapLabelsOf('nutrition_guidance')。nutrition-records.md 15.5）。quotations は O の文の後に並べる引用（record-quotations.md 14.2）。 */
export function SoapView({ soap, quotations, labels = soapLabels }: { soap: Soap; quotations?: ReactNode; labels?: Readonly<Record<SoapField, string>> }) {
  return (
    <>
      {soapFields.map((f) => (
        <div key={f}>
          <h5>{labels[f]}</h5>
          <p className="soap-text">{soap[f] === '' ? '（空）' : soap[f]}</p>
          {f === 'objective' && quotations}
        </div>
      ))}
    </>
  )
}
