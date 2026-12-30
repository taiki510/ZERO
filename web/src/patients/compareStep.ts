// 登録の重複の候補を開いて照らし合わせている間（docs/specs/patients-ui.md 4.3節の「開いて確かめる段」）に、候補の患者への書き込みを止める理由の文（HZ-005）。

import type { Demographics } from './api'
import type { RegState } from './registration'

/** 候補を照らし合わせている間に持つ、登録の途中のもの。input は、段に並べる入力した内容（登録の検査を通ったもの）。 */
export type CompareStage = { readonly reg: RegState; readonly input: Demographics }

/** ボタンを押せない形で残すところ（患者の情報・継続管理の札）に添える。 */
export const DECIDE_FIRST = '先に、同じ人かどうかを決めてください。'

/** 記録・変更の操作を出さない札（アレルギー、既往歴・他院の処方薬、保険・資格確認、予約）の本文の先頭に出す（#1499）。 */
export const RECORDING_BLOCKED = `今はここで記録・変更できません。${DECIDE_FIRST}`

/** 段の間に、開いている患者の画面（過去の記録など）へ移ろうとして、登録をやめたとき。候補を閉じたので、移る先の画面は出せない（#1510）。 */
export const CANDIDATE_CLOSED = '登録をやめ、照らし合わせていた患者を閉じました。その患者の記録を見るときは、患者を探して開いてください。'

/** ロックで消えた登録の入力。unclear は、送った登録ができたか分からない（送っている間を含む）・もう登録されている。 */
export type RegisterLoss = 'none' | 'input' | 'unclear'

/** ロックで登録の入力が消えたことの知らせ（patients-ui.md 4.3・10節。#1510）。だれの登録かは書かない（画面は、中身を持ち越さない）。 */
export const registerLostText: Record<Exclude<RegisterLoss, 'none'>, string> = {
  input: '新しい患者の登録の途中で、入力した内容がありました。画面のロックで消えています。まだ登録していないので、［新しい患者を登録する］からもう一度入れてください。',
  unclear: '新しい患者の登録の途中で、入力した内容がありました。画面のロックで消えています。もう登録されていることがあるので、入れ直す前に、患者を探して確かめてください。',
}
