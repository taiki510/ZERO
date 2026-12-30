/**
 * 打って探して選ぶ欄に、候補から選んでいない文字が残っているか（#1475、ui-guidelines.md 4節）。
 * typed は打っている途中の文字（選んだ値を出しているだけなら null）、picked は選んでいる値の名前（まだなければ空）。
 * 前後の空白（全角を含む）だけの違いは、同じとみなす。
 */
export const isUnpicked = (typed: string | null, picked: string): boolean => typed !== null && typed.trim() !== picked.trim()
