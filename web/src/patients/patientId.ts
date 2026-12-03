// 患者ID（内部の uuid）を表す専用の型（CLAUDE.md「患者IDは専用の型で表す」、#88）。
// 画面に出す患者番号（patientNumber）や、ほかの識別子（版・印・職員のID）と取り違えないよう、
// 素の string からは parsePatientId を通さないと作れない形にする。値はサーバーが返したものだけを使う
// （APIの応答を読むところ、api.ts で作る）。画面には出さない。
declare const patientIdBrand: unique symbol

export type PatientId = string & { readonly [patientIdBrand]: 'PatientId' }

/** 空でない文字列なら患者IDとして受け取る。形が違えば null（推測で補わない）。 */
export function parsePatientId(value: unknown): PatientId | null {
  return typeof value === 'string' && value.trim() !== '' ? (value as PatientId) : null
}
