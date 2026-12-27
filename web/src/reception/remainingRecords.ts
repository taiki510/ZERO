// 受付の取消が、残っている記録で止まったときの文（409 encounter-has-records。nutrition-records.md 15.11、preinterview.md 6.7、questionnaire-intake.md 6.8・17.11）。
// 種類の名前と頼む相手は、ここ1か所で決める（問診がある場合とない場合で、表と文を2つ持たない）。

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
  document: '文書',
}

const nameOf = (k: unknown): string => (typeof k === 'string' && Object.hasOwn(kindNames, k) ? kindNames[k] : undefined) ?? 'ほかの記録'

/** 書いた人（医師ではない）に頼む種類の文。取消・破棄できるのは書いた人だけなので、医師に頼ませない。 */
const askAuthors = (kinds: readonly unknown[]): string[] => [
  ...(kinds.includes('nutrition_record') ? ['栄養指導の記録は、書いた管理栄養士に頼んでください（確定した記録は取消、書きかけは破棄）。'] : []),
  ...(kinds.includes('preinterview') ? ['予診は、記録した職員に取消を頼んでください。'] : []),
]

/** 残っている種類と、頼む相手・することを書く。種類が分からなければ null（呼んだ側の文のまま）。 */
export function remainingRecordsText(kinds: unknown): string | null {
  if (!Array.isArray(kinds) || kinds.length === 0) return null
  const byDoctor = [...new Set(kinds.filter((k) => k !== 'nutrition_record' && k !== 'preinterview' && k !== 'questionnaire').map(nameOf))].join('・')
  if (kinds.includes('questionnaire')) {
    // 問診は医事職員が自分で外せるので、頼む文にしない。ほかも残っていれば、問診を外しただけでは取り消せないことが分かるように続ける。
    const asks = [...askAuthors(kinds), ...(byDoctor !== '' ? [`${byDoctor}は、診察した医師に取消（下書きなら破棄）を頼んでください。`] : [])].join('')
    return asks === ''
      ? 'この受付に問診が残っているため、取り消せません。［問診を開く］で結び付けを取り消してから、もう一度取り消してください。'
      : `この受付に問診とほかの記録が残っているため、取り消せません。問診は、［問診を開く］で結び付けを取り消してください。${asks}どれも残っていない状態にしてから、もう一度取り消してください。`
  }
  return [
    `この受付には、${[...new Set(kinds.map(nameOf))].join('・')}が残っているため、取り消せません。`,
    ...askAuthors(kinds),
    ...(byDoctor !== '' ? [`${byDoctor}は、診察した医師に確かめてもらってください（確定したものは取消、下書きなら書いた医師が破棄すると取り消せます）。`] : []),
    ...(kinds.includes('prescription') ? ['記録をすべて取消しても、処方は取消されません。'] : []),
  ].join('')
}
