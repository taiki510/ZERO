// 職種の名前（サーバーの応答の roles）を、帯1に出す日本語に直す（UI-2-2、#185）。
// 対応表の正本は docs/specs/ui-guidelines.md 9節。言葉は要求（REQ-701）の職種の呼び方にそろえる。
// 職種は権限の一覧から推し量らない。サーバーが返した名前だけを直す。

const roleLabels: Readonly<Record<string, string>> = {
  physician: '医師',
  nurse: '看護師',
  dietitian: '管理栄養士',
  clerk: '医事職員',
  admin: '管理者',
}

/**
 * 職種の名前を日本語にする。表にない名前（サーバーに新しい職種が足され、画面が追いついていないとき）は、
 * 隠さずに「不明な職種（名前）」と出す（前の職員のまま操作していないかを見分ける手がかりを消さないため）。
 */
export function roleLabel(role: string): string {
  return Object.hasOwn(roleLabels, role) ? (roleLabels[role] as string) : `不明な職種（${role}）`
}

/** 帯1に出す職種の文。複数なら「・」で並べ、職種がなければ「職種なし」。 */
export function rolesText(roles: readonly string[]): string {
  return roles.length === 0 ? '職種なし' : roles.map(roleLabel).join('・')
}
