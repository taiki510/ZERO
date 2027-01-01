import type { KeptInput } from './KeptInputs'

/** 確定の窓に出す注意（種類ごとに1つ。残っていなければ空）。 */
export function keptCautions(inputs: readonly KeptInput[]): readonly string[] {
  const of = (kind: KeptInput['kind']) => [...new Set(inputs.filter((k) => k.kind === kind).map((k) => k.from))].join('・')
  const rest = 'が残っています。写した文のほかは、この内容に入っていません。'
  return [...(of('input') === '' ? [] : [`保存できなかった入力（${of('input')}に書いたもの）${rest}`]), ...(of('choice') === '' ? [] : [`選ばなかった文（${of('choice')}）${rest}`])]
}
