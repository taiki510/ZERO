// 中途データの下見の読み方と、止まる理由・終わりの文の決め方の試験（実装の試験。#543、docs/specs/billing-link-m3-ui.md 14.3・14.4・14.8）。
// 画面での出方は medicalDataSend.acceptance.test.tsx（受入テスト）と medicalDataSection.test.tsx。架空のデータだけを使う。
import { describe, expect, it } from 'vitest'
import { UnexpectedResponseError } from '../auth/session'
import { parseMedicalDataView } from '../reception/api'
import { deletionCaution, parsePreview, requestsText, stopOf, unreadCaution, type Blocker } from './medicalData'

const b = (code: string, names: string[] = []): Blocker => ({ code, names, count: names.length, authors: [] })
const LAB = b('lab-claim-code-missing', ['架空血糖'])
const DOSE = b('dose-not-convertible', ['架空散'])

const stop = (blockers: Blocker[], o: Partial<Parameters<typeof stopOf>[1]> = {}) => stopOf(blockers, { turn: 'first', conflict: false, settled: false, requests: 0, ...o })
const endingText = (blockers: Blocker[], o: Partial<Parameters<typeof stopOf>[1]> = {}) => {
  const e = stop(blockers, o).ending
  return e === null ? null : `${e.lead}${e.strong}${e.rest}`
}

describe('14.4：止まる理由の終わりの文（HZ-106・HZ-107・HZ-168・HZ-170・HZ-171）', () => {
  it('MD-V14・HZ-107_会計済みで、手で入れるしかない理由だけなら、レセコンで会計に入っているかを先に確かめさせる（入っていないときだけ入れる。二重に入れない）', () => {
    expect(endingText([LAB], { settled: true })).toBe(
      'レセコンで会計に入っているかを確かめてください。入っていないときだけ、下の表「この受付の内容」をすべて、レセコンで入れてください。',
    )
    expect(endingText([LAB])).toBe('レセコンに、この受付の分がまだ入っていないことを確かめてから、下の表「この受付の内容」をすべて、レセコンで入れてください。')
  })

  it('14.3_「送らない検査」の枠に入れないよう書くのは、終わりの文が「入れないで」のときだけ', () => {
    expect(stop([b('patient-link-changed')]).hold).toBe(true)
    expect(stop([LAB, b('open-order-drafts')]).hold).toBe(true)
    for (const blockers of [[LAB], [b('open-order-drafts')], [b('medical-data-empty')]]) expect(stop(blockers).hold).toBe(false)
  })

  it('14.4_量に直せない処方と請求用コードのない検査が両方あれば、処方の訂正だけで送れるとは書かない', () => {
    const s = stop([DOSE, LAB])
    expect(s.reasons.join('')).not.toContain('訂正の確定の後に送れます')
    expect(endingText([DOSE, LAB])).not.toContain('処方を訂正しないときは')
    expect(s.beside).toBe('ZERO からは送れません（上の理由）。')
  })

  it('HZ-107_同じ日の別の受付で送っているときは、レセコンに入っていると言い切らず、その受付の会計連携で確かめさせる（PR #1020 の臨床安全 R3）', () => {
    expect(stop([b('same-day-medical-data-submitted')]).reasons).toEqual(['同じ日・同じ診療科の別の受付で、中途データを送っています。送信の結果は、その受付の会計連携で確かめてください。'])
  })

  it('知らない符号は黙って捨てず、符号を出し、手で入れる案内に進ませない。並びは「手」の理由より上', () => {
    const s = stop([LAB, b('something-new')])
    expect(s.reasons[0]).toContain('something-new')
    expect(s.enterAll).toBe(false)
    expect(endingText([LAB, b('something-new')])).toContain('まだレセコンに入れないでください。')
  })

  it('削除の後の新しい世代では、レセコンから削除したままであることを先頭に書く', () => {
    expect(stop([LAB], { turn: 'replace' }).lead).toContain('レセコンからは削除したままです。')
  })

  it('14.8_削除の窓の注意は、止まる理由がない・送るものがない受付では出さず、患者番号の対応が変わった受付では別の患者のおそれを書く', () => {
    expect(deletionCaution([])).toBeNull()
    expect(deletionCaution([b('medical-data-empty'), LAB])).toBeNull()
    expect(deletionCaution([LAB])).not.toContain('別の患者')
    expect(deletionCaution([b('patient-link-changed')])).toContain('この中途データは、別の患者の会計に入っているおそれがあります。管理者に知らせてください。')
  })
})

describe('14.5：台帳を読み直せない間に残す注意は、最後に読めた状態で決める（#1326。HZ-107）', () => {
  const of = (md: Record<string, unknown>) => unreadCaution(parseMedicalDataView({ submissionId: 's-md-1', ...md }))

  it.each([
    [{ status: 'unknown' }, 'send', '「不明」'],
    [{ status: 'sending' }, 'send', '「送信中」'],
    [{ status: 'conflict' }, 'send', '「相違」'],
    [{ status: 'accepted', deletion: 'unknown' }, 'deletion', '削除の結果が「不明」'],
    [{ status: 'partial', deletion: 'deleting' }, 'deletion', '削除を送信中'],
    [{ status: 'accepted', deletion: 'some_new_value' }, 'deletion', '削除の状態が分かりません'],
  ])('%o：残す', (md, about, last) => {
    expect(of(md)?.about).toBe(about)
    expect(of(md)?.text).toContain(last)
    expect(of(md)?.text).toMatch(about === 'send' ? /レセコンに手で入れないでください/ : /レセコンの中途データを手で直したり入れたりしないでください/)
  })

  it('中途データの状態がない応答：残す', () => expect(unreadCaution(null)?.text).toContain('レセコンに手で入れないでください'))

  it.each([
    ...['not_submitted', 'accepted', 'accepted_with_warning', 'partial', 'rejected'].map((status) => ({ status })),
    ...['deleted', 'rejected', 'still_present', 'not_delivered', 'auth_failure', 'other_terminal_in_use'].map((deletion) => ({ status: 'accepted', deletion })),
  ])('%o：結果が分かっているので残さない', (md) => expect(of(md)).toBeNull())
})

describe('14.3：記録がまだない栄養指導の依頼の知らせ（HZ-170）', () => {
  it('依頼がなければ出さず、止まる理由があるときは「このまま送れます」と書かない', () => {
    expect(requestsText(0, 'sendable')).toBeNull()
    expect(requestsText(1, 'sendable')).toContain('別の日の指導なら、このまま送れます。')
    for (const form of ['enter-all', 'blocked', 'sent'] as const) expect(requestsText(1, form)).not.toContain('このまま送れます')
  })
})

describe('下見の応答を読む（読めない内容を「送るものがない」と読ませない）', () => {
  const ok = {
    patientId: 'p-1',
    encounterId: 'e-1',
    externalPatientNumber: 'RS0001',
    contentsVersion: 'cv-1',
    drugs: [{ versionId: 'v-1', lineNo: 1, drugName: '架空錠', mode: 'uniform', amount: '1', unit: 'tablet', unitLabel: '錠', usageName: '毎食後', per: 'daily', timesPerDay: 3, durationKind: 'days', durationValue: 14, conversions: [] }],
    diseases: [],
    labs: [],
    nutrition: [],
    labsNotSent: [],
    nutritionRequestsAwaitingRecord: 0,
    blockers: [],
  }

  it('単位は符号でなく表示名を使う（UW-1-2）', () => {
    expect(parsePreview(ok).drugs[0]).toMatchObject({ unit: '錠', usageName: '毎食後' })
  })

  it.each([
    ['止まる理由がないのに内容の印がない', { contentsVersion: null }],
    ['止まる理由の一覧がない', { blockers: undefined }],
    ['処方の一覧がない', { drugs: undefined }],
    ['患者がない', { patientId: undefined }],
    ['依頼の数がない', { nutritionRequestsAwaitingRecord: undefined }],
  ])('%s応答は、形の誤りとして扱う', (_name, over) => {
    expect(() => parsePreview({ ...ok, ...over })).toThrow(UnexpectedResponseError)
  })
})
