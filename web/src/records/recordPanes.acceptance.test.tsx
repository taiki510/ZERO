// #821 (3)（リスクA）の受入テスト（実装前。テスト担当が、実装より先に、実装者とは独立に書いた）：診察画面の記録の面・確定の帯・確定の窓・衝突の見比べ・予診の並び。
// 正本は #821 の【画面の設計】の4節・5節・7節・8節、その追補（「(3) の実装の前に残っていた点の決定」。下では「追補」）と、docs/specs/visual-design.md の VD-5-1・5-3・5-14・5.9節、ui-guidelines.md の4節。
// 照らすのは、文・順番・操作の結果と、共通部品の種類の印（data-variant・data-state・data-part）だけ。クラス名と部品の内側は決めない。
// 高さ・余白・折り返し・見えているかは jsdom では測れないので、通し試験 web/e2e/record-panes-layout.e2e.ts が受け持つ。
// 名前の頭が【回帰】の試験は、実装の前から通る（作り直しで落としてはいけないものの守り）。架空の患者・架空の値だけを使う。
import { cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { PatientsEnvContext } from '../patients/env'
import { RewritePanel } from './CorrectionParts'
import { PreinterviewPanel } from './PreinterviewPanel'
import {
  acceptedAt, at, band, button, card, confirmDialog, doctor, draftOf, field, footer, headRow, isBefore, labels, names, numberOf, nurse, open, openConfirm, people, plainButtons, preinterview, press, problem, randomOf, reasonField, recordPane, recOf, reply, sendButton,
  serve, settle, soapOf, squeeze, text, toConfirm, type, variant, verOf, weightQuote, type Enc, type Json, type Rec, type Server, type Soap,
} from './recordPanesKit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 60000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const bodyFocus = () => document.activeElement === null || document.activeElement === document.body
/** 下書きが1件ある受付／第1版を確定した記録を訂正している受付。 */
const drafting = (soap: Soap = soapOf('前'), over: Partial<Rec> = {}) => recOf('r-1', { draft: draftOf(soap), ...over })
const correcting = () => recOf('r-1', { versions: [verOf('r-1', 1, soapOf('第1版'))], draft: draftOf(soapOf('直した'), { versionNumber: 2, attemptNumber: 1, reason: '架空の理由：書き間違い' }) })
const kinds = [
  ['記録', false, drafting],
  ['訂正', true, correcting],
] as const

// ───────── 確定の帯 ─────────

describe('#821 (3) 確定の帯（画面の設計4節。VD-5-1・VD-5-3・UI-7-9）', () => {
  it.each(kinds)('%sの下書き：保存は通常、破棄は控えめ、確定は重い操作の形で、それぞれ1つだけある。確定を主な操作（primary）の形にしない', async (_, correction, make) => {
    await open(serve({ records: [make()] }))
    expect(variant(button('下書きを保存する', footer())), '保存').toBe('normal')
    expect(variant(button('下書きを破棄する', footer())), '破棄').toBe('quiet')
    expect(variant(button(toConfirm, footer())), '確定').toBe('heavy')
    expect(button(toConfirm, footer()).textContent).toBe(correction ? '内容を確かめて訂正を確定する' : '内容を確かめて確定する')
  })

  it('確定へ進む保存を待つ間：確定のボタンは aria-disabled（disabled にしない）でフォーカスが残り、続けて押しても窓は1つ・保存は1回・確定は0回。放すと、保存できた内容の窓が開く', async () => {
    const server = serve({ records: [drafting()] })
    await open(server)
    type(field('plan'), '待つ前に書いた計画')
    const release = server.hold('put')
    const confirm = button(toConfirm)
    confirm.focus()
    await press(confirm)
    expect(confirm.getAttribute('aria-disabled')).toBe('true')
    expect(confirm.disabled).toBe(false)
    expect(variant(confirm), '待つ間も、共通の部品の押せない形になる').toBe('heavy')
    expect(document.activeElement).toBe(confirm)
    await press(confirm)
    await press(confirm)
    expect(confirmDialog()).toBeNull()
    await release()
    expect(screen.getAllByRole('dialog')).toHaveLength(1)
    expect(text(confirmDialog())).toContain('待つ前に書いた計画')
    expect(server.sentOf('put')).toHaveLength(1)
    expect(server.sentOf('finalize')).toHaveLength(0)
  })

  it('保存に失敗した（403）：帯は「保存できませんでした（上の知らせを見てください）」。知らせは帯より上にあり、「下を見てください」と書かない。入力は残り、サーバーの下書きは変わらない', async () => {
    const server = serve({ records: [drafting()] })
    await open(server)
    type(field('plan'), '保存できなかった計画')
    server.plan('put', { answer: () => problem(403, 'forbidden') })
    await press(button('下書きを保存する'))
    expect(band()).toBe('保存できませんでした（上の知らせを見てください）')
    const notice = [...document.querySelectorAll('.notice, [data-kind]')].find((n) => text(n).startsWith('保存できませんでした') || text(n).includes('権限'))
    expect(notice, '失敗の知らせ').toBeDefined()
    expect(isBefore(notice!, footer())).toBe(true)
    expect(field('plan')!.value).toBe('保存できなかった計画')
    expect(server.record('r-1')!.draft!.soap).toEqual(soapOf('前'))
  })
})

describe('#821 (3) 共通部品のボタン（VD-5-14）：記録の面・見出しの行・確定の帯・窓に、素のボタンを残さない', () => {
  const none = (where: string, ...roots: Element[]) => expect(roots.flatMap(plainButtons), `${where}に残っている素のボタン`).toEqual([])
  it('下書きを書いている', async () => {
    await open(serve({ records: [drafting()] }))
    none('下書き', headRow(), recordPane(), footer())
  })
  it('診察を始める前', async () => {
    await open(serve({ status: 'accepted' }))
    none('診察を始める前', headRow(), recordPane(), footer())
  })
  it('確定した記録（訂正あり・取消した記録・版の一覧と版の中身・取消した内容を開いた後）', async () => {
    const voiding = { voidedBy: doctor, voidedAt: at('10:50'), reason: '架空の取り違え' }
    await open(serve({ status: 'examination_finished', records: [recOf('r-1', { versions: [verOf('r-1', 1, soapOf('一')), verOf('r-1', 2, soapOf('二'))] }), recOf('r-2', { versions: [verOf('r-2', 1, soapOf('取消'))], voiding })] }))
    await press(button('古い版を見る', card('r-1')))
    await press(within(card('r-1')).getAllByRole('button', { name: 'この版を開く' })[1]!)
    await press(button('取消した内容を開く', card('r-2')))
    expect(text(card('r-1'))).toContain('一の訴え')
    none('確定した記録', headRow(), recordPane(), footer())
  })
  it('衝突の見比べと、切り替えの確かめの窓', async () => {
    const server = serve({ records: [drafting()] })
    await conflictOf(server)
    none('衝突', recordPane(), footer())
    await press(button('保存されている内容に切り替える'))
    none('切り替えの窓', screen.getByRole('dialog'))
  })
  it('取消した記録から書き直す面（写す先と写す元の患者は別の行に出たまま、選んだ記録の ID だけを1回渡す）', async () => {
    const source = (id: string, name: string) => ({ recordId: id, patient: { patientNumber: '207', name, nameKana: 'カクウ', birthDate: '1961-02-03' }, clinicalAt: at('09:30'), voidedAt: at('10:20'), reason: '架空の取り違え', voidedAddendumCount: 0, hasQuotations: true })
    vi.stubGlobal('fetch', vi.fn(async () => reply({ encounterId: 'e-1', patientId: people['e-1'].patientId, items: [source('r-8', '架空 写一'), source('r-9', '架空 写二')] })))
    const copied = vi.fn()
    render(
      <PatientsEnvContext value={{ onUnauthorized: () => undefined, onForbidden: () => undefined }}>
        <RewritePanel encounterId="e-1" patient={people['e-1']} encounterLine="" serviceDate="2026/12/12" sending={false} onCopy={copied} onClose={() => undefined} />
      </PatientsEnvContext>,
    )
    await settle()
    fireEvent.click(screen.getAllByRole('radio')[1]!)
    const panel = screen.getByRole('region', { name: /^取消した記録から書き直す/ })
    expect(text(panel)).toContain(squeeze(`書き直す先（この受付）：患者ID ${numberOf('e-1')}`))
    expect(text(panel)).toContain(squeeze('選んだ記録：患者ID 0000207 架空 写二'))
    await press(button('この記録を写す', panel))
    expect(copied.mock.calls).toEqual([['r-9']])
    none('書き直しの面', panel)
  })
  it.each(kinds)('%sの確定の窓', async (_, __, make) => {
    await open(serve({ records: [make()] }))
    none('確定の窓', await openConfirm())
  })
})

// ───────── 状態の札 ─────────

describe('#821 (3) 記録の状態の見せ方（ui-guidelines.md 4節の表、画面の設計8節の「下書き・確定・取消が見分けられる：記録」）', () => {
  const voiding = { voidedBy: doctor, voidedAt: at('10:50'), reason: '架空の取り違え' }
  const three = () => [
    recOf('r-1', { versions: [verOf('r-1', 1, soapOf('一'))] }),
    recOf('r-2', { versions: [verOf('r-2', 1, soapOf('旧')), verOf('r-2', 2, soapOf('二'))] }),
    recOf('r-3', { versions: [verOf('r-3', 1, soapOf('三'))], voiding }),
  ]
  it('確定・訂正あり・取消の3件が並ぶ受付：カードごとに、その記録の状態の札が1つ出て、取り違えない。下書きの札はどのカードにもない', async () => {
    await open(serve({ status: 'examination_finished', records: three() }))
    const states = (id: string) => [...card(id).querySelectorAll('[data-state]')].map((l) => l.getAttribute('data-state'))
    expect(states('r-1')).toEqual(['confirmed'])
    expect(states('r-2')).toEqual(['corrected'])
    expect(states('r-3')).toEqual(['voided'])
  })
  it('【回帰】札にしても、記録の番号・版・確定した職員と時刻・取消した職員と時刻と理由・診療の日時は、そのカードの見出しに残る。取消した中身は、開くまで出ない', async () => {
    await open(serve({ status: 'examination_finished', records: three() }))
    const head = (id: string) => text(within(card(id)).getAllByRole('heading')[0]!)
    for (const t of ['記録1', '確定', '第1版', '架空 一郎', '10:41', '診療の日時', '09:55']) expect(head('r-1'), t).toContain(squeeze(t))
    for (const t of ['記録2', '訂正あり', '第2版', '架空 一郎', '10:41']) expect(head('r-2'), t).toContain(squeeze(t))
    for (const t of ['記録3', '取消', '架空 一郎', '10:50', '架空の取り違え']) expect(head('r-3'), t).toContain(squeeze(t))
    expect(text(card('r-3'))).not.toContain('三の訴え')
    expect(text(card('r-2'))).toContain('二の訴え')
    expect(text(card('r-2')), '古い版の中身は、開くまで出ない').not.toContain('旧の訴え')
  })
  it('【回帰】版の一覧：今の版と訂正済みの版が行ごとに見分けられ、開いた古い版の中身は「訂正済み」の帯の下に出る。版の応答の患者が違えば中身を出さない', async () => {
    const server = serve({ status: 'examination_finished', records: three() })
    await open(server)
    await press(button('古い版を見る', card('r-2')))
    const rows = () => within(card('r-2')).getAllByRole('button', { name: 'この版を開く' }).map((b) => b.closest('tr, li')!)
    expect(rows()).toHaveLength(2)
    expect(text(rows()[0]!)).toContain('第2版')
    expect(text(rows()[0]!)).not.toContain('訂正済み')
    expect(text(rows()[1]!)).toContain('第1版')
    expect(text(rows()[1]!)).toContain('訂正済み')
    await press(within(rows()[1] as HTMLElement).getByRole('button', { name: 'この版を開く' }))
    await waitFor(() => expect(text(card('r-2'))).toContain('旧の訴え'))
    const inside = fetch
    vi.stubGlobal('fetch', async (input: RequestInfo | URL, init?: RequestInit) => {
      const r = await inside(input, init)
      return /\/versions\//.test(String(input)) ? reply({ ...((await r.json()) as Json), patientId: 'p-2', subjective: '別の患者の訴え' }) : r
    })
    await press(within(rows()[1] as HTMLElement).getByRole('button', { name: 'この版を開く' }))
    expect(text()).not.toContain('別の患者の訴え')
    expect(text(card('r-2'))).toContain('読み込めませんでした')
  })
  it('【回帰】取消の窓と破棄の窓：対象の患者・受付と、取消する版の中身・消えないこと・理由の欄が減らない。理由がなければ送らない。［やめる］では何も送らない', async () => {
    const server = serve({ status: 'in_examination', records: [recOf('r-1', { versions: [verOf('r-1', 1, soapOf('一'))] })] })
    await open(server)
    await press(button('取消にする', card('r-1')))
    const d = await screen.findByRole('dialog', { name: '記録を取消にする' })
    for (const t of [numberOf('e-1'), '架空　太郎', 'カクウ　タロウ', '1980/01/01', '男', '09:55', '第1版', ...Object.values(soapOf('一')), '取消した記録は消えません']) expect(text(d), t).toContain(squeeze(t))
    expect(plainButtons(d)).toEqual([])
    expect(variant(button('取消にする', d))).toBe('heavy')
    await press(button('取消にする', d))
    expect(server.sentOf('void')).toHaveLength(0)
    await press(button('やめる', d))
    expect(server.sent).toEqual([])
    cleanup()

    const second = serve({ records: [drafting()] })
    await open(second)
    await press(button('下書きを破棄する'))
    const x = await screen.findByRole('dialog', { name: '下書きを破棄する' })
    for (const t of [numberOf('e-1'), '架空　太郎', '1980/01/01', '破棄した下書きは戻せません']) expect(text(x), t).toContain(squeeze(t))
    expect(variant(button('破棄する', x))).toBe('heavy')
    await press(button('破棄する', x))
    expect(second.sentOf('discard')).toHaveLength(0)
    fireEvent.change(within(x).getByRole('textbox'), { target: { value: '架空の理由' } })
    await press(button('破棄する', x))
    expect(second.sentOf('discard')).toHaveLength(1)
    expect(second.record('r-1')).toBeUndefined()
  })
})

// ───────── 確定の窓 ─────────

/** 窓の、対象の患者の枠と、内容の区画。 */
const partsOf = (d: HTMLElement) => ({ patient: d.querySelector<HTMLElement>('[data-part="dialog-patient"]'), region: within(d).getAllByRole('region')[0]! })

describe('#821 (3) 記録の確定の窓（画面の設計4節・7節。visual-design.md 5.9節。HZ-006・HZ-110）', () => {
  it.each(kinds)('%sの確定の窓：対象の患者の枠に氏名・カナ・患者ID・生年月日・性別が出て、枠と操作は送る区画の外にある。［やめる］は通常、確定は重い操作の形', async (_, correction, make) => {
    await open(serve({ records: [make()] }))
    const d = await openConfirm()
    const { patient, region } = partsOf(d)
    expect(patient, '対象の患者の枠（DialogPatient）').not.toBeNull()
    for (const t of ['架空　太郎', 'カクウ　タロウ', numberOf('e-1'), '1980/01/01', '満46歳', '男']) expect(text(patient), t).toContain(squeeze(t))
    expect(text(patient)).not.toContain(numberOf('e-2'))
    expect(region.contains(patient)).toBe(false)
    const cancel = button('やめる', d)
    expect(region.contains(cancel)).toBe(false)
    expect(region.contains(sendButton())).toBe(false)
    expect(isBefore(patient!, region) && isBefore(region, cancel) && isBefore(cancel, sendButton()), '患者 → 内容 → やめる → 確定の順').toBe(true)
    expect(region.tabIndex, 'キーボードで内容を送れる').toBe(0)
    expect(variant(cancel)).toBe('normal')
    expect(variant(sendButton())).toBe('heavy')
    expect(sendButton().textContent).toBe(correction ? '訂正を確定する' : '確定する')
    expect(document.activeElement, '開いた直後のフォーカスを、実行のボタンに置かない（UI-5-4）').not.toBe(sendButton())
  })

  it('【回帰】記録の窓の中身が減らない：受付・診療の日時・確定の重さの文が窓に、SOAP の4欄の見出しと全文（長い文・空の欄も）・引用が区画の中にある', async () => {
    const long = `${'架空の長い訴え。'.repeat(200)}終わりの1文`
    const server = serve({ records: [drafting({ subjective: long, objective: '所見', assessment: '', plan: '計画の1行目\n計画の2行目' }, {})] })
    server.record('r-1')!.draft!.quotations = [weightQuote()]
    await open(server)
    const d = await openConfirm()
    for (const t of ['09:55 受付', '内科', '診療の日時 2026/12/12 09:55', '確定すると、この内容は書き換えられません', '受付の状態は「診察終了」になります']) expect(text(d), t).toContain(squeeze(t))
    const { region } = partsOf(d)
    for (const name of names) expect(within(region).getAllByRole('heading').some((h) => labels[name].test(h.textContent ?? '')), name).toBe(true)
    for (const t of [long, '所見', '計画の1行目\n計画の2行目', '体重', '64.2']) expect(text(region), t.slice(0, 20)).toContain(squeeze(t))
    expect(text(region), '空の欄も、空と分かる').toContain('（空）')
  })

  it('【回帰】訂正の窓の中身が減らない：版の移り（第1版 → 第2版）・第1版が残ること・訂正の理由・直した4欄の文', async () => {
    await open(serve({ records: [correcting()] }))
    const d = await openConfirm()
    for (const t of ['第1版 → 第2版', '「訂正済み」として残り、書き換えられません']) expect(text(d), t).toContain(squeeze(t))
    const { region } = partsOf(d)
    for (const t of ['架空の理由：書き間違い', ...Object.values(soapOf('直した'))]) expect(text(region), t).toContain(squeeze(t))
    expect(text(region)).not.toContain('第1版の訴え')
  })

  it('【回帰】書き直しの窓には、取消した記録から写した文であることが出る。処方・検査の指示・次回の目安の行も減らない（医師。読めないときは「確かめられませんでした」）', async () => {
    const record = drafting()
    record.draft!.rewriteOf = { recordId: 'r-0', versionId: 'r-0-v1', voidedAt: at('10:20') }
    await open(serve({ records: [record] }), 'e-1', { canPrescribe: true })
    const d = await openConfirm()
    for (const t of ['書き直し：取消した記録', 'から写した文章です', 'この受付の処方', 'この受付の検査の指示：', '記録を確定すると、この受付に検査の指示を足せなくなります', '次回の目安']) expect(text(d), t).toContain(squeeze(t))
  })

  it.each(kinds)('%sの窓の並び（追補2節。HZ-115）：送る区画の先頭に、処方・検査の指示・栄養指導の依頼の行がこの順で出て、確かめられなかった引用の注意・4欄はその後。次回の目安の行は区画の外（前）にある。読めなかった検査と依頼は、注意の印になる', async (_, correction, make) => {
    const server = serve({ records: [make()] })
    server.record('r-1')!.draft!.quotations = [weightQuote({ sourceState: 'unknown' })]
    await open(server, 'e-1', { canPrescribe: true, permissions: ['order.nutrition_request.confirm.view'] })
    const d = await openConfirm()
    const { region } = partsOf(d)
    const inside = text(region)
    const order = [
      'この受付の処方：', '記録を確定すると、この受付に処方を足せなくなります', 'この受付の検査の指示：確かめられませんでした', '記録を確定すると、この受付に検査の指示を足せなくなります',
      'この受付の栄養指導の依頼：確かめられませんでした', '記録を確定すると、この受付に依頼を足せなくなります', '出所の状態を確かめられなかった引用が1件あります', ...(correction ? ['訂正の理由：架空の理由：書き間違い', '直したの訴え', '直したの計画'] : ['前の訴え', '前の計画']),
    ]
    expect.soft(order.filter((t) => !text(d).includes(squeeze(t))), '窓に出ていない文').toEqual([])
    const places = order.map((t) => inside.indexOf(squeeze(t)))
    expect.soft(order.filter((_t, i) => places[i] === -1), '区画の中にない文').toEqual([])
    expect.soft(places, '区画の中の順').toEqual([...places].sort((a, b) => a - b))
    expect.soft(places[0], '処方の行が区画の先頭').toBe(0)
    expect.soft(inside, '次回の目安の行は、送ると隠れる区画の中に置かない').not.toContain('次回の目安')
    const guide = text(d).indexOf('次回の目安')
    expect.soft(guide, '次回の目安の行').toBeGreaterThan(-1)
    expect.soft(guide, '次回の目安の行は、区画より前').toBeLessThan(text(d).indexOf(inside))
    const marks = [...d.querySelectorAll('[data-mark="caution"]')].filter((m) => text(m).startsWith('確かめられませんでした'))
    expect(marks, '検査と依頼の「確かめられませんでした」の、注意の印').toHaveLength(2)
  })

  it.each(kinds)('%s：窓に出た4欄・理由と、送る revision と、確定された版が同じ。別の患者・受付へは送らない。前の版は変わらない', async (_, correction, make) => {
    const server = serve({ records: [make()] })
    await open(server)
    type(field('assessment'), '窓の前に直した評価')
    const d = await openConfirm()
    const shown = text(partsOf(d).region)
    const draft = server.record('r-1')!.draft!
    const old = structuredClone(server.record('r-1')!.versions)
    await press(sendButton())
    const [sent] = server.sentOf('finalize')
    expect(sent!.body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', versionNumber: correction ? 2 : 1, expectedRevision: draft.revision })
    const versions = server.record('r-1')!.versions
    expect(versions).toHaveLength(correction ? 2 : 1)
    for (const value of Object.values(versions[versions.length - 1]!.soap)) expect(shown).toContain(squeeze(value))
    expect(versions[versions.length - 1]!.soap.assessment).toBe('窓の前に直した評価')
    if (correction) expect(versions[0]).toEqual(old[0])
    expect(server.crossed).toEqual([])
    expect(confirmDialog()).toBeNull()
    expect(text(card('r-1'))).toContain('窓の前に直した評価')
  })

  it('出所が変わった引用がある：確定は押せず、押せない理由が操作のすぐ上に出る。押しても送らない。［やめる］で閉じると、フォーカスは body でなく止まった引用の行にあり、下書きは変わらない', async () => {
    const server = serve({ records: [drafting()] })
    server.record('r-1')!.draft!.quotations = [weightQuote({ sourceState: 'withdrawn' })]
    await open(server)
    const before = structuredClone(server.record('r-1'))
    const d = await openConfirm()
    expect(sendButton().disabled || sendButton().getAttribute('aria-disabled') === 'true').toBe(true)
    expect(variant(sendButton())).toBe('heavy')
    const why = [...d.querySelectorAll('[role="status"], .notice, [data-kind]')].find((n) => text(n).includes('出所が変わった引用が1件あります'))
    expect(why, '押せない理由').toBeDefined()
    const { region } = partsOf(d)
    expect(region.contains(why!), '理由は、送ると隠れる区画の中に置かない').toBe(false)
    expect(isBefore(region, why!) && isBefore(why!, button('やめる', d))).toBe(true)
    await press(sendButton())
    expect(server.sentOf('finalize')).toHaveLength(0)
    await press(button('やめる', d))
    expect(bodyFocus()).toBe(false)
    expect(document.activeElement?.closest('li, [role="group"]')?.textContent).toContain('体重')
    expect(server.record('r-1')).toEqual(before)
  })

  it('【回帰】二度押し：確定を続けて押しても送るのは1回で、確定した版は1つ。送っている間は、やめる・確定とも効かず Esc でも閉じない', async () => {
    const server = serve({ records: [drafting()] })
    await open(server)
    const d = await openConfirm()
    const release = server.hold('finalize')
    const go = sendButton()
    fireEvent.click(go)
    fireEvent.click(go)
    await settle()
    expect(text(d)).toContain('確定しています')
    fireEvent.click(button('やめる', d))
    fireEvent.keyDown(d, { key: 'Escape' })
    await settle()
    expect(confirmDialog()).not.toBeNull()
    await release()
    expect(server.sentOf('finalize')).toHaveLength(1)
    expect(server.record('r-1')!.versions).toHaveLength(1)
  })

  it.each([
    ['500（サーバーでは終わっていた）', true, () => problem(500, 'internal-error')],
    ['500（終わっていない）', false, () => problem(500, 'internal-error')],
    ['応答がない（終わっていた）', true, () => { throw new TypeError('network') }],
  ] as [string, boolean, () => Response][])('確定が %s：窓は閉じず「確かめられませんでした」と出て、押せるのは［やめる］（通常）と［確定されたか確かめる］だけ。確かめても版は1つで、窓の中身と同じ', async (_, wrote, answer) => {
    const server = serve({ records: [drafting()] })
    await open(server)
    await openConfirm()
    server.plan('finalize', { wrote, answer })
    await press(sendButton())
    const d = confirmDialog()!
    expect(text(d)).toContain('確定できたかどうか確かめられませんでした')
    expect(text(d)).not.toContain('確定できませんでした')
    expect(within(d).getAllByRole('button').map((b) => b.textContent)).toEqual(['やめる', '確定されたか確かめる'])
    expect(variant(button('やめる', d))).toBe('normal')
    expect(plainButtons(d)).toEqual([])
    expect(partsOf(d).patient, '分からない間も、対象の患者が出ている').not.toBeNull()
    await press(button('確定されたか確かめる', d))
    expect(server.record('r-1')!.versions.map((v) => v.soap)).toEqual([soapOf('前')])
    expect(confirmDialog()).toBeNull()
  })

  it.each([
    ['権限がない（403）', () => problem(403, 'forbidden'), '記録は確定していません。この操作をする権限がありません。'],
    ['受付が取り消された（409）', () => problem(409, 'encounter-cancelled'), 'この受付は取り消されています'],
    ['開いている患者・受付と合わない（409）', () => problem(409, 'record-context-mismatch'), 'この画面は、開いている患者・受付と合いません'],
    ['書き手でない（403）', () => problem(403, 'not-draft-author'), 'この下書きは別の利用者のもの'],
  ])('【回帰】確定が断られた：%s。窓が閉じて、記録の面に理由が出る。「確定しました」は出ず、版はできない。4欄の文は消えず、フォーカスは body に落ちない', async (_, answer, why) => {
    const server = serve({ records: [drafting()] })
    await open(server)
    await openConfirm()
    server.plan('finalize', { answer })
    await press(sendButton())
    await waitFor(() => expect(confirmDialog()).toBeNull())
    expect(text(recordPane())).toContain(squeeze(why))
    expect(text()).not.toContain('確定しました')
    expect(server.record('r-1')!.versions).toHaveLength(0)
    expect(server.record('r-1')!.draft!.soap).toEqual(soapOf('前'))
    expect(field('subjective')?.value).toBe('前の訴え')
    expect(bodyFocus()).toBe(false)
  })
})

// ───────── 書けなくなる3つの場合のフォーカス（#1372 の R2） ─────────

describe('#821 (3) #1372 の R2・UI-7-6：保存が断られて書けなくなったとき、フォーカスは body でなく、その理由の知らせに移る', () => {
  it.each([
    ['開いている患者・受付と合わない', () => problem(409, 'record-context-mismatch'), 'この画面は、開いている患者・受付と合いません。保存していません。'],
    ['書き手でない', () => problem(403, 'not-draft-author'), 'この下書きは別の利用者のものなので、保存・確定できません。'],
    ['受付が取り消された', () => problem(409, 'encounter-cancelled'), 'この受付は取り消されています。'],
  ])('%s：理由の知らせにフォーカスがあり、4欄は書けず、保存・確定・破棄は押せない。サーバーの下書きは変わらない', async (_, answer, why) => {
    const server = serve({ records: [drafting()] })
    await open(server)
    type(field('plan'), '断られる計画')
    server.plan('put', { answer })
    const save = button('下書きを保存する')
    save.focus()
    await press(save)
    await waitFor(() => expect(bodyFocus()).toBe(false))
    expect(text(document.activeElement)).toContain(squeeze(why))
    expect(document.activeElement!.contains(footer()), '画面全体でなく、知らせにある').toBe(false)
    for (const name of names) expect(field(name) === null || field(name)!.readOnly, name).toBe(true)
    for (const b of within(footer()).queryAllByRole<HTMLButtonElement>('button')) expect(b.disabled || b.getAttribute('aria-disabled') === 'true', b.textContent ?? '').toBe(true)
    expect(server.record('r-1')!.draft!.soap).toEqual(soapOf('前'))
    expect(text(), '出したままの理由は1つ').toContain(squeeze(why))
  })
})

// ───────── 衝突の見比べ ─────────

const MINE = 'この画面の入力で保存する'
const THEIRS = '保存されている内容に切り替える'
/** この画面で A を直し、別の画面が S・日時（訂正なら理由も）を直した衝突を起こす。 */
async function conflictOf(server: Server) {
  await open(server)
  const correction = server.record('r-1')!.draft!.versionNumber > 1
  server.otherScreen('r-1', { soap: { ...server.record('r-1')!.draft!.soap, subjective: '別の画面の訴え', assessment: '別の画面の評価' }, clinicalAt: at('09:50'), ...(correction ? { reason: '別の画面の理由' } : {}) })
  type(field('assessment'), 'この画面の評価')
  await press(button('下書きを保存する'))
  await screen.findByRole('button', { name: MINE })
}
/** 見比べの片側（見出しの列）の文字。表でも、2つの箱を並べた形でも読む。 */
function side(title: string): string {
  const heads = [...recordPane().querySelectorAll('h3, h4, h5, th, [role="columnheader"], [role="heading"]')].filter((h) => text(h) === squeeze(title))
  expect(heads, `見出し「${title}」`).toHaveLength(1)
  const head = heads[0]!
  if (head instanceof HTMLTableCellElement) return [...head.closest('table')!.rows].map((r) => text(r.cells[head.cellIndex] ?? null)).join('｜')
  return text(head.parentElement)
}

describe('#821 (3) 衝突の見比べ（画面の設計4節。HZ-104・HZ-110）', () => {
  it.each(kinds)('%s：選ぶ2つのボタンは、知らせの後・比べる内容の前に1つずつある。［保存されている内容に切り替える］は通常の形', async (_, __, make) => {
    await conflictOf(serve({ records: [make()] }))
    const mine = button(MINE)
    const theirs = button(THEIRS)
    const notice = [...recordPane().querySelectorAll('.notice, [data-kind]')].find((n) => text(n).includes('この画面の入力は、まだ保存されていません'))
    expect(notice, '衝突の知らせ').toBeDefined()
    const contents = [...recordPane().querySelectorAll('*')].find((el) => el.children.length === 0 && text(el) === '保存されている内容')!
    expect(contents).toBeDefined()
    for (const b of [mine, theirs]) {
      expect(isBefore(notice!, b) || notice!.contains(b), `${b.textContent} は知らせの後`).toBe(true)
      expect(isBefore(b, contents), `${b.textContent} は比べる内容の前`).toBe(true)
    }
    expect(variant(theirs)).toBe('normal')
    expect(variant(mine), '共通部品').not.toBeNull()
  })

  it.each(kinds)('【回帰】%s：左右の中身を取り違えない。4欄と、違う診療の日時（訂正は理由も）が、それぞれの見出しの側にだけ出る', async (_, correction, make) => {
    await conflictOf(serve({ records: [make()] }))
    const server = side('保存されている内容')
    const screenSide = side('この画面の入力')
    for (const t of ['別の画面の訴え', '別の画面の評価', '09:50', ...(correction ? ['別の画面の理由'] : [])]) {
      expect(server, t).toContain(squeeze(t))
      expect(screenSide, t).not.toContain(squeeze(t))
    }
    for (const t of ['この画面の評価', '09:55', ...(correction ? ['架空の理由：書き間違い'] : [])]) {
      expect(screenSide, t).toContain(squeeze(t))
      expect(server, t).not.toContain(squeeze(t))
    }
  })

  it.each(kinds)('【回帰】%s：［この画面の入力で保存する］は、「この画面の入力」に見せたとおりを送る。確定・破棄はされず、選ぶまで何も送らない', async (_, correction, make) => {
    const server = serve({ records: [make()] })
    await conflictOf(server)
    const shown = side('この画面の入力')
    const sent = server.sent.length
    await settle()
    expect(server.sent).toHaveLength(sent)
    await press(button(MINE))
    if (server.sentOf('put').length === 1) await press(button('下書きを保存する')) // 選んだ後の保存は、自動でもボタンでもよい
    await waitFor(() => expect(server.record('r-1')!.draft!.soap.assessment).toBe('この画面の評価'))
    const d = server.record('r-1')!.draft!
    for (const value of Object.values(d.soap)) expect(shown).toContain(squeeze(value))
    expect(d.clinicalAt).toBe(acceptedAt)
    if (correction) expect(d.reason).toBe('架空の理由：書き間違い')
    expect(server.record('r-1')!.versions).toHaveLength(correction ? 1 : 0)
    expect(server.sentOf('finalize')).toHaveLength(0)
    expect(server.sentOf('discard')).toHaveLength(0)
    expect(bodyFocus()).toBe(false)
  })

  it.each(kinds)('【回帰】%s：［保存されている内容に切り替える］は確かめの窓を通す。［やめる］なら入力も下書きも変わらず、捨てるとサーバーの内容が4欄に入る。何も書き込まない', async (_, correction, make) => {
    const server = serve({ records: [make()] })
    await conflictOf(server)
    const sent = server.sent.length
    await press(button(THEIRS))
    await press(button('やめる', screen.getByRole('dialog', { name: 'この画面の入力を捨てます' })))
    expect(side('この画面の入力')).toContain('この画面の評価')
    await press(button(THEIRS))
    await press(button('入力を捨てて切り替える', screen.getByRole('dialog', { name: 'この画面の入力を捨てます' })))
    expect(field('subjective')!.value).toBe('別の画面の訴え')
    expect(field('assessment')!.value).toBe('別の画面の評価')
    if (correction) expect(reasonField()!.value).toBe('別の画面の理由')
    expect(server.sent).toHaveLength(sent)
    expect(bodyFocus()).toBe(false)
  })
})

// ───────── 文言 ─────────

describe('#821 (3) 診察を始める前の文（画面の設計5節の1行目）', () => {
  it.each([
    ['accepted', '受付済み'],
    ['pre_examined', '予診済み'],
  ])('受付の状態が %s（%s）：「まだ診察を始めていません（その状態の名前）。［診察を始める］を押すと記録を書けます。」と出て、押すと開いている患者で1回だけ始まり、4欄が書けるようになる', async (status, label) => {
    const server = serve({ status })
    await open(server)
    expect(text(recordPane())).toContain(squeeze(`まだ診察を始めていません（${label}）。［診察を始める］を押すと記録を書けます。`))
    expect(text(recordPane())).not.toContain('この受付はまだ「')
    for (const n of names) expect(field(n)?.readOnly ?? true, '始める前は書けない').toBe(true)
    await press(button('診察を始める', recordPane()))
    expect(server.sentOf('start').map((s) => [s.enc, s.body.patientId])).toEqual([['e-1', 'p-1']])
    expect(field('subjective')!.readOnly).toBe(false)
    expect(text(recordPane())).not.toContain('まだ診察を始めていません')
  })
})

// ───────── 参照の面の予診 ─────────

const rowsOf = (root: HTMLElement) => [...root.querySelectorAll<HTMLElement>('article[data-preinterview-id]')]
const referencePane = () => screen.getByRole('region', { name: '参照' })
/** 測った順：聞き取りだけ（長い）→ 血圧 → 聞き取りだけ → 血圧と体重 → 聞き取りだけ。10:03 の血圧だけは、10:15 の測り直しより後（10:22）に記録した（測った順と記録した順が逆の組）。 */
const mixed = (): Json[] => [
  preinterview('pi-1', '09:58', {}, `${'架空の長い聞き取り。'.repeat(40)}終わり`),
  preinterview('pi-2', '10:03', { systolic_bp: '138', diastolic_bp: '82' }, null, { recordedAt: at('10:22') }),
  preinterview('pi-3', '10:08', {}, '後からの聞き取り'),
  preinterview('pi-4', '10:15', { systolic_bp: '126', diastolic_bp: '74', body_weight: '63.8' }, '測り直し'),
  preinterview('pi-5', '10:20', {}, '最後の聞き取り'),
]

describe('#821 (3) 参照の面の予診（画面の設計4節。HZ-006・HZ-131）', () => {
  it('予診が5件：測定値のある予診が先、同じ組の中は測った日時の新しい順に並び（後から記録した古い血圧は、新しい測り直しより下）、どの予診にもその測った日時と値が出る。隠れる予診はない', async () => {
    await open(serve({ records: [drafting()], preinterviews: { 'e-1': mixed() } }))
    await waitFor(() => expect(rowsOf(referencePane())).toHaveLength(5))
    const rows = rowsOf(referencePane())
    expect(rows.map((r) => r.dataset.preinterviewId)).toEqual(['pi-4', 'pi-2', 'pi-5', 'pi-3', 'pi-1'])
    for (const [i, time] of ['10:15', '10:03', '10:20', '10:08', '09:58'].entries()) expect(text(rows[i]!), time).toContain(time)
    expect(text(rows[0]!)).toContain('126')
    expect(text(rows[0]!)).not.toContain('138')
    expect(text(rows[1]!)).toContain('138')
    expect(text(rows[4]!)).toContain('終わり')
  })

  it('【回帰】予診が並んでいても、［O欄に引用］はその予診の値を引用する（新しい血圧の行を押すと、新しい予診の測定だけが送られる）', async () => {
    const server = serve({ records: [drafting()], preinterviews: { 'e-1': mixed() } })
    await open(server)
    await waitFor(() => expect(rowsOf(referencePane())).toHaveLength(5))
    const row = rowsOf(referencePane()).find((r) => text(r).includes('126'))!
    await press(within(row).getAllByRole('button', { name: /O欄に引用/ })[0]!)
    await waitFor(() => expect(server.sentOf('put').length).toBeGreaterThan(0))
    const quoted = server.sentOf('put').flatMap((s) => ((s.body.quotations ?? []) as { sourceId: string }[]).map((q) => q.sourceId))
    expect([...new Set(quoted)].sort()).toEqual(['pi-4-diastolic_bp', 'pi-4-systolic_bp'])
  })

  it.each([
    ['測定値のある予診だけ', [preinterview('a', '09:58', { body_weight: '64.2' }), preinterview('b', '10:03', { body_weight: '64.0' }), preinterview('c', '10:08', { body_weight: '63.9' })], ['c', 'b', 'a']],
    ['聞き取りだけの予診だけ', [preinterview('a', '09:58', {}, '一'), preinterview('b', '10:03', {}, '二')], ['b', 'a']],
    ['1件', [preinterview('a', '09:58', {}, '一')], ['a']],
  ])('%s：新しい順に並ぶ', async (_, list, order) => {
    await open(serve({ records: [drafting()], preinterviews: { 'e-1': list as Json[] } }))
    await waitFor(() => expect(rowsOf(referencePane())).toHaveLength(order.length))
    expect(rowsOf(referencePane()).map((r) => r.dataset.preinterviewId)).toEqual(order)
  })

  const voidedAs = (reason: string): Json => ({ voiding: { voidedBy: nurse, voidedAt: at('10:30'), reason } })
  it('取消した予診（追補1節。HZ-131・HZ-133）：取消した血圧の測った日時が最も新しくても、有効な血圧・有効な聞き取りだけの予診のどちらよりも下に並ぶ。「取消」の札・理由・［取消した内容を開く］が残り、取消した値は、開くまで出ない。並びの読み上げの名前が、その順を言う', async () => {
    const list = [preinterview('ok', '10:03', { systolic_bp: '138', diastolic_bp: '82' }), preinterview('talk', '10:08', {}, '有効な聞き取り'), preinterview('gone', '10:20', { systolic_bp: '176', diastolic_bp: '98' }, '取消した聞き取り', voidedAs('架空の測り違い'))]
    await open(serve({ records: [drafting()], preinterviews: { 'e-1': list } }))
    await waitFor(() => expect(rowsOf(referencePane())).toHaveLength(3))
    const rows = rowsOf(referencePane())
    expect(rows.map((r) => [...r.querySelectorAll('[data-state="voided"]')].map(text)), '「取消」の札は、取消した予診にだけ付く').toEqual(rows.map((r) => (r.dataset.preinterviewId === 'gone' ? ['取消'] : [])))
    const gone = rows.find((r) => r.dataset.preinterviewId === 'gone')!
    for (const t of ['10:20', '架空の測り違い', '架空 看子']) expect(text(gone), t).toContain(squeeze(t))
    expect(button('取消した内容を開く', gone)).toBeDefined()
    for (const t of ['176', '98mm', '取消した聞き取り']) expect(text(referencePane()), t).not.toContain(t)
    expect.soft(rows.map((r) => r.dataset.preinterviewId)).toEqual(['ok', 'talk', 'gone'])
    expect(rows[0]!.closest('ol, ul')!.getAttribute('aria-label')).toBe('この受付の予診（測定値のあるものが先、取消は最後）')
  })

  it('取消した予診が2件（追補1節）：測定値があってもなくても同じ組で、測った日時の新しい順。有効な予診は、測った日時が同じなら、記録した日時の新しいほうが上', async () => {
    const list = [
      preinterview('gone-bp', '09:50', { systolic_bp: '176', diastolic_bp: '98' }, null, voidedAs('架空の理由一')),
      preinterview('first', '10:03', { systolic_bp: '138', diastolic_bp: '82' }, null, { recordedAt: at('10:04') }),
      preinterview('second', '10:03', { systolic_bp: '126', diastolic_bp: '74' }, null, { recordedAt: at('10:22') }),
      preinterview('gone-talk', '10:20', {}, '取消した聞き取り', voidedAs('架空の理由二')),
    ]
    await open(serve({ records: [drafting()], preinterviews: { 'e-1': list } }))
    await waitFor(() => expect(rowsOf(referencePane())).toHaveLength(4))
    expect(rowsOf(referencePane()).map((r) => r.dataset.preinterviewId)).toEqual(['second', 'first', 'gone-talk', 'gone-bp'])
  })

  it('【回帰】取消した予診だけの受付（追補1節。HZ-133）：有効な予診がないことの注意が、件数つきで出る', async () => {
    await open(serve({ records: [drafting()], preinterviews: { 'e-1': [preinterview('g1', '10:03', { body_weight: '64.2' }, null, voidedAs('架空')), preinterview('g2', '10:08', {}, '二', voidedAs('架空'))] } }))
    await waitFor(() => expect(rowsOf(referencePane())).toHaveLength(2))
    expect(text(referencePane())).toContain('この受付に、有効な予診はありません（取消2件）。')
  })

  it('【回帰】予診の画面（画面P）は、取消した予診があっても、並びも並びの名前も変えない（追補1節）', async () => {
    serve({ preinterviews: { 'e-1': [preinterview('gone', '09:58', { body_weight: '64.2' }, null, voidedAs('架空')), preinterview('talk', '10:03', {}, '一'), preinterview('ok', '10:08', { body_weight: '64.0' })] } })
    const { container } = render(
      <PatientsEnvContext value={{ onUnauthorized: () => undefined, onForbidden: () => undefined }}>
        <PreinterviewPanel encounterId="e-1" patientId={people['e-1'].patientId} accessReason={null} canRecord />
      </PatientsEnvContext>,
    )
    await waitFor(() => expect(rowsOf(container)).toHaveLength(3))
    expect(rowsOf(container).map((r) => r.dataset.preinterviewId)).toEqual(['gone', 'talk', 'ok'])
    expect(rowsOf(container)[0]!.closest('ol, ul')!.getAttribute('aria-label')).toBe('この受付の予診（測った日時の順）')
  })

  it('【回帰】予診の画面（画面P。記録できる職員）の並びは変えない：測った順のまま', async () => {
    serve({ preinterviews: { 'e-1': mixed() } })
    const { container } = render(
      <PatientsEnvContext value={{ onUnauthorized: () => undefined, onForbidden: () => undefined }}>
        <PreinterviewPanel encounterId="e-1" patientId={people['e-1'].patientId} accessReason={null} canRecord />
      </PatientsEnvContext>,
    )
    await waitFor(() => expect(rowsOf(container)).toHaveLength(5))
    expect(rowsOf(container).map((r) => r.dataset.preinterviewId)).toEqual(['pi-1', 'pi-2', 'pi-3', 'pi-4', 'pi-5'])
  })

  it('【回帰】別の患者の応答の予診は出さない。別の患者の受付へ移ると、前の患者の予診は残らず、移った先の予診だけが出る', async () => {
    await open(serve({ records: [drafting()], preinterviews: { 'e-1': mixed() }, preinterviewPatient: 'p-2' }))
    expect(rowsOf(document.body)).toEqual([])
    expect(text()).not.toContain('126')
    cleanup()
    const view = await open(serve({ records: [drafting()], preinterviews: { 'e-1': mixed(), 'e-2': [preinterview('x-1', '10:30', { body_weight: '71.5' }, '別の患者の聞き取り')] } }))
    await waitFor(() => expect(rowsOf(referencePane())).toHaveLength(5))
    await view.openEncounter('e-2')
    await waitFor(() => expect(rowsOf(referencePane()).map((r) => r.dataset.preinterviewId)).toEqual(['x-1']))
    expect(text()).not.toContain('126')
  })
})

// ───────── 主な防御を、順番を変えても成り立つか（design-and-verification.md 3.5） ─────────

/**
 * 操作：書く・保存・別の画面の保存（衝突）・見比べの2つの選び方・確定の窓を開いてやめる／確定する／結果が分からない後に確かめる・訂正・取消・破棄・新しい記録・別の患者の受付へ移る。
 * 操作ごとに照らすこと：
 *   1 確定した版は、後から変わらない・消えない。増えるのは、確定を送ったときだけ
 *   2 確定された版の中身は、その直前に窓の区画に出ていた文と同じ
 *   3 書き込みの患者・受付は、いつも開いている受付のもの（crossed が空）
 *   4 カードの札（文字）は、サーバーのその記録の状態と同じ
 *   5 画面の4欄に、もう1人の患者の文が出ない
 */
describe('#821 (3) 主な防御（患者の取り違え・確定した版の書き換え・状態の見せ方）を、操作の順番を入れ替えて確かめる', () => {
  const seeds = [821, 8213, 20261231]
  const done = new Map<string, number>()
  const operations = ['write', 'save', 'other', 'mine', 'theirs', 'confirmThenLeave', 'finalize', 'unknown', 'correct', 'void', 'discard', 'new', 'move'] as const
  type Operation = (typeof operations)[number]

  it.each(seeds)('種 %i：70回の操作のどの後でも、5つの決まりが成り立つ', async (seed) => {
    const random = randomOf(seed)
    const own = { 'e-1': '一番目', 'e-2': '二番目' } as const
    const server = serve({ records: [recOf('r-1', { draft: draftOf(soapOf(own['e-1'])) }), recOf('r-9', { enc: 'e-2', draft: draftOf(soapOf(own['e-2'])) })] })
    const view = await open(server)
    let here: Enc = 'e-1'
    let n = 0
    const log: string[] = []
    /** サーバーの、確定した版の写し。 */
    const frozen = new Map<string, string>()
    const failures = () => `種 ${seed}、操作の列 ${log.join(' → ')}`
    const has = (name: string | RegExp) => {
      const b = screen.queryAllByRole<HTMLButtonElement>('button', { name })[0]
      return b !== undefined && !b.disabled && b.getAttribute('aria-disabled') !== 'true' ? b : null
    }
    const mineDraft = () => server.state.records.find((r) => r.enc === here && r.draft !== null)
    const finalizeNow = async (unknown: boolean) => {
      const shown = text(partsOf(confirmDialog()!).region)
      const count = server.state.records.reduce((sum, r) => sum + r.versions.length, 0)
      const target = mineDraft()!
      if (unknown) server.plan('finalize', { wrote: random(2) === 0, answer: () => problem(500, 'internal-error') })
      await press(sendButton())
      if (unknown) await press(button('確定されたか確かめる', confirmDialog()!))
      expect(server.state.records.reduce((sum, r) => sum + r.versions.length, 0), failures()).toBe(count + 1)
      const v = target.versions[target.versions.length - 1]!
      for (const value of Object.values(v.soap)) expect(shown, failures()).toContain(squeeze(value))
      frozen.set(v.versionId, JSON.stringify(v))
    }
    const reasonThen = async (dialogName: string, action: string) => {
      const d = await screen.findByRole('dialog', { name: dialogName })
      fireEvent.change(within(d).getByRole('textbox'), { target: { value: '架空の理由' } })
      await press(button(action, d))
    }
    /** 行えたら true（その場面にない操作は飛ばす）。 */
    const run = async (op: Operation): Promise<boolean> => {
      const writable = field('subjective') !== null && !field('subjective')!.readOnly
      if (op === 'write') {
        if (!writable) return false
        type(field(names[random(4)]!), `${own[here]}の文${++n}`)
        if (reasonField() !== null) type(reasonField(), `${own[here]}の理由${n}`)
        return true
      }
      if (op === 'save') {
        const b = has('下書きを保存する')
        if (b === null) return false
        await press(b)
        return true
      }
      if (op === 'other') {
        const r = mineDraft()
        if (!writable || r === undefined) return false
        server.otherScreen(r.id, { soap: { ...r.draft!.soap, plan: `${own[here]}の別の画面の計画${++n}` } })
        type(field('assessment'), `${own[here]}の衝突する評価${n}`)
        await press(has('下書きを保存する')!)
        return screen.queryByRole('button', { name: MINE }) !== null
      }
      if (op === 'mine') {
        const b = has(MINE)
        if (b === null) return false
        await press(b)
        return true
      }
      if (op === 'theirs') {
        const b = has(THEIRS)
        if (b === null) return false
        await press(b)
        await press(button('入力を捨てて切り替える'))
        return true
      }
      if (op === 'confirmThenLeave' || op === 'finalize' || op === 'unknown') {
        const b = has(toConfirm)
        if (b === null) return false
        await press(b)
        if (confirmDialog() === null) return false
        if (op === 'confirmThenLeave') await press(button('やめる', confirmDialog()!))
        else await finalizeNow(op === 'unknown')
        return true
      }
      if (op === 'correct') {
        const b = has('訂正する')
        if (b === null) return false
        await press(b)
        return true
      }
      if (op === 'void') {
        const b = has('取消にする')
        if (b === null) return false
        await press(b)
        await reasonThen('記録を取消にする', '取消にする')
        return true
      }
      if (op === 'discard') {
        const b = has('下書きを破棄する')
        if (b === null) return false
        await press(b)
        if (screen.queryByRole('dialog', { name: '下書きを破棄する' }) === null) return false
        await reasonThen('下書きを破棄する', '破棄する')
        return true
      }
      if (op === 'new') {
        const b = has('この受付に新しい記録を書く')
        if (b === null) return false
        await press(b)
        return true
      }
      here = here === 'e-1' ? 'e-2' : 'e-1'
      await view.openEncounter(here)
      return true
    }

    for (let i = 0; i < 70; i++) {
      // その場面で行える操作の中から選ぶ（行えない操作は飛ばして、次の候補を試す）
      const rest: Operation[] = [...operations]
      for (;;) {
        const op = rest.splice(random(rest.length), 1)[0]
        if (op === undefined) throw new Error(`行える操作がない。${failures()}`)
        if (!(await run(op))) continue
        log.push(op)
        done.set(op, (done.get(op) ?? 0) + 1)
        break
      }
      expect(screen.queryByRole('dialog'), failures()).toBeNull()
      // 1
      const versions = server.state.records.flatMap((r) => r.versions)
      expect(versions.map((v) => v.versionId).sort(), failures()).toEqual([...frozen.keys()].sort())
      for (const v of versions) expect(JSON.stringify(v), failures()).toBe(frozen.get(v.versionId))
      // 3
      expect(server.crossed, failures()).toEqual([])
      const stray = server.sent.filter((s) => s.body.patientId !== people[s.enc!].patientId)
      expect(stray, failures()).toEqual([])
      expect(server.sent.every((s) => s.enc !== null), failures()).toBe(true)
      // 4
      for (const r of server.state.records.filter((x) => x.enc === here && x.versions.length > 0)) {
        const head = text(within(card(r.id)).getAllByRole('heading')[0]!)
        const last = r.versions[r.versions.length - 1]!.versionNumber
        const expected = r.voiding !== null ? '取消' : last > 1 ? '訂正あり' : '確定'
        expect(/取消|訂正あり|確定/.exec(head)?.[0], failures()).toBe(expected)
      }
      // 5
      const other = own[here === 'e-1' ? 'e-2' : 'e-1']
      for (const name of names) expect(field(name)?.value ?? '', failures()).not.toContain(other)
      expect(text(recordPane()), failures()).not.toContain(other)
    }
  })

  it('上の3つの列で、どの操作も1回以上行われている（飛ばされたままの操作がない）', () => {
    expect(operations.filter((op) => (done.get(op) ?? 0) === 0)).toEqual([])
  })
})
