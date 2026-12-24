// 受付の取消が、残っている記録で止まったときの文（409 encounter-has-records。nutrition-records.md 15.11、preinterview.md 6.7）。

/** 残っている記録の種類の符号（サーバーの IEncounterRecordPresence.RecordKind）。 */
const kindNames: Record<string, string> = {
  clinical_record: '医師の記録',
  nutrition_record: '栄養指導の記録',
  preinterview: '予診',
  questionnaire: '問診',
  prescription: '処方',
  lab_order: '検査の指示',
  disease: '病名',
  nutrition_request: '栄養指導の依頼',
  next_visit_guide: '次回の目安',
}

/** 残っている種類をすべて並べ、頼む相手とすることを書く。種類が分からなければ null（呼んだ側の文のまま）。 */
export function remainingRecordsText(kinds: unknown): string | null {
  if (!Array.isArray(kinds) || kinds.length === 0) return null
  const nameOf = (k: unknown): string => (typeof k === 'string' && Object.hasOwn(kindNames, k) ? kindNames[k] : undefined) ?? 'ほかの記録'
  const names = [...new Set(kinds.map(nameOf))]
  const others = [...new Set(kinds.filter((k) => k !== 'nutrition_record' && k !== 'preinterview').map(nameOf))]
  return [
    `この受付には、${names.join('・')}が残っているため、取り消せません。`,
    ...(kinds.includes('nutrition_record') ? ['栄養指導の記録は、書いた管理栄養士に頼んでください（確定した記録は取消、書きかけは破棄）。'] : []),
    ...(kinds.includes('preinterview') ? ['予診は、記録した職員に取消を頼んでください。'] : []),
    ...(others.length > 0 ? [`${others.join('・')}は、診察した医師に確かめてもらってください（確定したものは取消、下書きなら書いた医師が破棄すると取り消せます）。`] : []),
    ...(kinds.includes('prescription') ? ['記録をすべて取消しても、処方は取消されません。'] : []),
  ].join('')
}
