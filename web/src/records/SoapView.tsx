// 記録の4欄を読むだけで出す部品（版の表示・取消した記録・印刷の窓で同じ形）。
import type { ReactNode } from 'react'
import parts from './recordParts.module.css'
import { soapFields, soapLabels, soapText, type Soap, type SoapField } from './api'

/** 欄の名前は記録の種類で違う（栄養指導の記録は soapLabelsOf('nutrition_guidance')。nutrition-records.md 15.5）。quotations は O の文の後に並べる引用（record-quotations.md 14.2）。quoted は、引用が1件でもあるか（quotations は引用がなくても部品を受け取るので、別に渡す）。 */
export function SoapView({ soap, quotations, quoted = false, labels = soapLabels }: { soap: Soap; quotations?: ReactNode; quoted?: boolean; labels?: Readonly<Record<SoapField, string>> }) {
  return (
    <>
      {soapFields.map((f) => (
        <div key={f}>
          <h5 className={parts.fieldTitle}>{labels[f]}</h5>
          <p className={`${parts.text} soap-text`}>{soapText(soap[f], f === 'objective' && quoted)}</p>
          {f === 'objective' && quotations}
        </div>
      ))}
    </>
  )
}
