// レセコンの患者との照らしで止まったときの、覚える理由と文（docs/specs/billing-link-m3-ui.md 15.2・15.3、docs/specs/orca-adapter.md 4節。#1636）。
// 守ること：
// - 止まった項目は名前だけを出す。レセコンの側の値は出さない（番号を打ち間違えたとき、関係のない患者の情報になる）。
// - 「合わせるために直す」と読める文を書かない。直す前に、氏名（漢字）と住所を見て同じ人かを確かめさせる（HZ-106）。
// - 手で入れるのを止める文は、時刻や読み直しで終わらせない（「確かめが済むまで」。HZ-107）。
// - 結果が分からない送信があるうちは「送っていません」と言い切らず、直接受け付ける・手で入れる案内も出さない（HZ-107）。

export type PatientStopCode = 'mismatch' | 'not-found' | 'not-canonical' | 'link-changed'

/** 送信が照らしで止まった理由（来院と中途データで別々に覚える。画面を離れると消える。15.3）。 */
export type PatientStop = {
  readonly code: PatientStopCode
  /** 照らしたレセコンの患者番号（対応づけている番号）。 */
  readonly number: string
  readonly different: readonly string[]
  readonly notComparable: readonly string[]
  /** 結果が分からない送信の確かめ直しで返ったか（最初の送信は届いているかもしれない）。 */
  readonly recheck: boolean
  /** この理由を覚えた後に送った分の結果が、分からないままになったことがあるか。 */
  readonly sentAfter: boolean
}

const codes: Readonly<Record<string, PatientStopCode>> = {
  'receipt-patient-identity-mismatch': 'mismatch',
  'receipt-patient-not-found': 'not-found',
  'receipt-patient-number-not-canonical': 'not-canonical',
  'patient-link-changed': 'link-changed',
}

const strings = (v: unknown): string[] => (Array.isArray(v) ? v.filter((x): x is string => typeof x === 'string') : [])

/** 409 の符号と本文から、覚える理由を作る。照らしの符号でなければ null。本文のほかの項目は読まない。 */
export function patientStopOf(type: string, body: Record<string, unknown>, number: string, recheck: boolean): PatientStop | null {
  const code = codes[type]
  if (code === undefined) return null
  return { code, number, different: strings(body.differentItems), notComparable: strings(body.notComparableItems), recheck, sentAfter: false }
}

/** 「レセコンにも入れないで」に当たる理由か（別の患者の会計に入るおそれ。番号の形が違うだけのときは違う）。 */
export const isHold = (s: PatientStop | null): boolean => s !== null && s.code !== 'not-canonical'

/**
 * 覚えた理由を、読めた台帳で捨ててよいか（15.3 の「覚えた理由を捨てる時」）。理由を覚えた後の送信が届いていれば捨てる。
 * 確かめ直しで返った理由は、届いているのが最初の送信（照らしの前に送った分）かもしれないので、その後に送っていなければ残す。
 */
export function arrivedAfter(s: PatientStop, status: string): boolean {
  return (!s.recheck || s.sentAfter) && (status === 'accepted' || status === 'accepted_with_warning' || status === 'partial')
}

const itemNames: Readonly<Record<string, string>> = { nameKana: '氏名カナ', birthDate: '生年月日', sex: '性別' }
const itemName = (v: string) => itemNames[v] ?? `不明な項目（${v}）`

/** 違う項目がなく、比べられない項目だけか（「合いません」と言わない）。 */
export const onlyNotComparable = (s: Pick<PatientStop, 'different' | 'notComparable'>) => s.different.length === 0 && s.notComparable.length > 0

/** 括弧の中：「違う項目：生年月日、性別。比べられない項目：氏名カナ」。 */
export function itemsText(s: Pick<PatientStop, 'different' | 'notComparable'>): string {
  const part = (head: string, items: readonly string[]) => (items.length === 0 ? [] : [`${head}：${items.map(itemName).join('、')}`])
  const parts = [...part('違う項目', s.different), ...part('比べられない項目', s.notComparable)]
  return parts.length === 0 ? '違う項目：不明' : parts.join('。')
}

/** 知らせの中身：文、太字の文、続きの文、番号つきの手順。 */
export type StopText = { readonly lead: string; readonly strong?: string; readonly rest?: string; readonly steps?: readonly string[] }

const hold = '確かめが済むまで、レセコンにも入れないでください。'
const holdAnyState = `どの状態でも、${hold}`
const findNumber = 'レセコンの画面で、この患者の今の番号を確かめて、管理者に知らせてください（付け替えは今の版ではできません）。'
const tellAdmin = '別の人か、言い切れないときは、管理者に知らせてください。'
/** 直す側（直す前に、本人の書類で確かめさせる）。 */
const fixSide = (s: Pick<PatientStop, 'different' | 'notComparable'>) =>
  onlyNotComparable(s) ? '本人の書類で確かめて、欠けている側か、読みの形が違う側を直' : '本人の書類で確かめて誤っている側を直'

// ---- 対応づけ（15.2） ----

export function linkMismatchText(s: Pick<PatientStop, 'number' | 'different' | 'notComparable'>): StopText {
  const only = onlyNotComparable(s)
  return {
    lead: only
      ? `レセコンの患者番号 ${s.number} の患者と、この患者を比べられません（${itemsText(s)}）。対応づけていません。`
      : `レセコンの患者番号 ${s.number} の患者は、この患者と合いません（${itemsText(s)}）。対応づけていません。`,
    steps: [
      '番号の打ち間違いがないか、レセコンの画面で確かめてください。',
      `氏名（漢字）と住所も見て、同じ人と確かめられたら、${fixSide(s)}し、もう一度対応づけてください。`,
      '別の人か、言い切れないときは、この番号では対応づけないでください。',
    ],
  }
}

// ---- 来院（15.3 の「来院の文」と、確かめ直しの表） ----

/** now は通常の文、before は「送った結果が分からない間」（送っていないと言い切らない）。read・unread は確かめ直しで返った理由の、台帳を読み直せたか。 */
export type VisitStopForm = 'now' | 'before' | 'recheck' | 'recheck-unread'

/** 来院の知らせの形。番号の形が違うときだけ、読み直して「未送信」と分かれば通常の文（直接受け付ける案内）に戻す。 */
export function visitStopForm(s: PatientStop, o: { unsure: boolean; read: boolean; unread: boolean; notSubmitted: boolean }): VisitStopForm {
  if (o.unsure) return 'before'
  if (!s.recheck || s.sentAfter) return 'now'
  if (o.unread) return 'recheck-unread'
  return s.code === 'not-canonical' && o.read && o.notSubmitted ? 'now' : 'recheck'
}

const notCanonicalHead = 'この患者のレセコンの患者番号が、レセコンの形と違う形で対応づけられてい'

export function visitStopText(s: PatientStop, form: VisitStopForm, resend: boolean): StopText {
  const arrived =
    form === 'recheck-unread'
      ? '最初の送信がレセコンに届いたかは、まだ分かりません（来院の状態も読み直せていません）。'
      : '最初の送信がレセコンに届いたかは、読み直した来院の状態で確かめてください。'
  const again = form === 'recheck' || form === 'recheck-unread'
  switch (s.code) {
    case 'mismatch': {
      const only = onlyNotComparable(s)
      const head = only ? `レセコンの患者番号 ${s.number} の患者と、この患者を比べられ` : `レセコンの患者番号 ${s.number} の患者が、この患者と合`
      const lead =
        form === 'before'
          ? `前に送ろうとしたとき、${head}${only ? '' : 'い'}ませんでした（${itemsText(s)}）。`
          : `要対応：${head}${only ? '' : 'わ'}ないため、${again ? `もう一度は送りませんでした（${itemsText(s)}）。${arrived}` : `来院を送っていません（${itemsText(s)}）。`}`
      return {
        lead,
        strong: again ? holdAnyState : hold,
        steps: [
          'レセコンの画面で氏名（漢字）と住所も見て、同じ人かを確かめてください。',
          `同じ人と確かめられたら、${fixSide(s)}${again ? 'してください。来院の状態が「未送信」なら、もう一度送ってください。' : 'し、もう一度送ってください。'}`,
          tellAdmin,
        ],
      }
    }
    case 'not-found':
      return {
        lead:
          form === 'before'
            ? `前に送ろうとしたとき、レセコンに、患者番号 ${s.number} の患者が見つかりませんでした。`
            : `要対応：レセコンに、患者番号 ${s.number} の患者が見つからないため、${again ? `もう一度は送りませんでした。${arrived}` : '来院を送っていません。'}`,
        strong: again ? holdAnyState : hold,
        rest: findNumber,
      }
    case 'link-changed': {
      const tail = 'レセコンにも入れないで、管理者に知らせてください。'
      if (form === 'before') return { lead: `前に送ろうとしたとき、この患者のレセコンの患者番号の対応が変わっていました。${tail}` }
      if (again) return { lead: `要対応：レセコンの患者番号の対応が変わったため、もう一度は送りませんでした。${arrived}${tail}` }
      return { lead: `要対応：前に送った後で、この患者のレセコンの患者番号の対応が変わっています。来院を${resend ? '送り直して' : '送って'}いません。${tail}` }
    }
    case 'not-canonical':
      if (form === 'before') return { lead: `前に送ろうとしたとき、${notCanonicalHead}ました。`, strong: '結果が分かるまで、レセコンで受け付けないでください（二重になります）。' }
      if (form === 'recheck') return { lead: `要対応：${notCanonicalHead}るため、もう一度は送りませんでした。${arrived}`, strong: '「受理」「送信中」「不明」なら、レセコンに手で入れないでください（二重になります）。' }
      if (form === 'recheck-unread') return { lead: `要対応：${notCanonicalHead}るため、もう一度は送りませんでした。${arrived}`, strong: '結果が分かるまで、レセコンで受け付けないでください（二重になります）。' }
      return {
        lead: `要対応：${notCanonicalHead}ます（先頭の 0 がない、など）。このまま送ると、二重の受付に気づけないため、来院を送っていません。管理者に知らせてください。付け替えは今の版ではできないので、この受付は、レセコンに同じ受付がないことを確かめてから、レセコンで直接受け付けてください。`,
        strong: '処方・病名・検査・栄養指導も、ZERO からは送れません。',
        rest: '医師の記録の確定の後に、内容を医師（栄養指導は管理栄養士）に確かめて、レセコンで入れてください。',
      }
  }
}

// ---- 中途データ（15.3 の「中途データ」の表） ----

/** 14.4 の表に足す理由の文。unsure は、送った結果が分からない間（番号の形だけ、手で入れる方へ向かわせない文に替える）。 */
export function medicalReasonText(s: PatientStop, unsure: boolean): string {
  switch (s.code) {
    case 'mismatch': {
      const only = onlyNotComparable(s)
      return (
        (only ? `レセコンの患者番号 ${s.number} の患者と、この患者を比べられません（${itemsText(s)}）。` : `レセコンの患者番号 ${s.number} の患者が、この患者と合いません（${itemsText(s)}）。`) +
        `レセコンの画面で氏名（漢字）と住所も見て、同じ人かを確かめてください。同じ人と確かめられたら、${fixSide(s)}すと送れます。`
      )
    }
    case 'not-found':
      return `レセコンに、患者番号 ${s.number} の患者が見つかりません。${findNumber}`
    case 'link-changed':
      return '結び付けの後に、レセコンの患者番号の対応が変わりました。'
    case 'not-canonical':
      return (
        `${notCanonicalHead}ます（先頭の 0 がない、など）。` +
        (unsure ? '結果が分かるまで、下の表の内容を、レセコンに手で入れないでください（二重になります）。' : '付け替えるまで、ZERO からは送れません。管理者に知らせてください。')
      )
  }
}

/** 「止」の終わりの文（14.4 の順1の代わり）。 */
export const medicalHoldEnding = (s: PatientStop) => ({
  lead: '',
  strong: hold,
  rest: `この受付の来院も、別の患者で受け付けているおそれがあります。${s.code === 'not-found' ? '' : tellAdmin}`,
})

const medicalCause = (s: PatientStop): string => {
  switch (s.code) {
    case 'mismatch':
      return onlyNotComparable(s) ? `レセコンの患者番号 ${s.number} の患者と、この患者を比べられないため` : `レセコンの患者番号 ${s.number} の患者が、この患者と合わないため`
    case 'not-found':
      return `レセコンに、患者番号 ${s.number} の患者が見つからないため`
    case 'link-changed':
      return 'レセコンの患者番号の対応が変わったため'
    case 'not-canonical':
      return `${notCanonicalHead}るため`
  }
}
const itemsNote = (s: PatientStop) => (s.code === 'mismatch' ? `（${itemsText(s)}）` : '')
/** 次にすること（「見つからない」は番号を確かめる。PR #1666 の臨床安全 R4）。 */
const medicalNext = (s: PatientStop) => (s.code === 'not-found' ? findNumber : tellAdmin)

/** 確かめ直しが断られた理由の文（14.5 の表に足す行）。 */
export const medicalRecheckReason = (s: PatientStop) => `${medicalCause(s)}、もう一度は送りませんでした${itemsNote(s)}。`

/** 中途データの知らせを、14.4 の形（1つも送っていません）にできないときの文。 */
export function medicalHeldText(s: PatientStop, o: { unread: boolean; unsure: boolean }): StopText {
  const again = s.recheck && !s.sentAfter
  if (again)
    return {
      lead: `${medicalRecheckReason(s)}${
        o.unread
          ? '中途データの状態も読み直せなかったため、最初の送信がレセコンに届いたかは、まだ分かりません。'
          : '最初の送信がレセコンに届いたかは、読み直した中途データの状態で確かめてください。'
      }`,
      strong: o.unread ? hold : holdAnyState,
      rest: medicalNext(s),
    }
  if (o.unsure || !o.unread)
    return {
      lead: `前に中途データを送ろうとしたとき、${medicalCause(s).replace(/ため$/, 'という理由で止まりました')}${itemsNote(s)}。${o.unread ? '中途データの状態も読み直せていません。' : ''}`,
      strong: hold,
      rest: medicalNext(s),
    }
  return {
    lead: `${medicalCause(s).replace(`患者番号 ${s.number} の患者`, s.code === 'not-found' ? 'この患者番号の患者' : '患者番号の患者')}、中途データを送れませんでした（ここからは送っていません）。中途データの状態も読み直せていません。`,
    strong: hold,
    rest: medicalNext(s),
  }
}

// ---- 性別を比べられるか（15.2・15.6） ----

/** ZERO の性別が男か女のときだけ、レセコンと比べられる（「その他」「不明」は比べない。orca-adapter.md 4.1）。 */
export const sexComparable = (sex: string) => sex === 'male' || sex === 'female'
