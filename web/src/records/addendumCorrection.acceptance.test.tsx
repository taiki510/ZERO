// #658（リスクA）の受入テスト（実装前）：追記の訂正の画面（docs/specs/record-addenda.md 6.3、チケット #658 の【画面の設計】1〜5節）。
// 実装より先に、実装者とは別に qa が書いた。架空の患者だけを使う。偽のサーバーと探し方は addendumTestkit.test.tsx（合わせ込みはそこだけ）。
// 患者の識別（HZ-147）：送る版・受付・患者が、その追記の最新の版と、元の記録の行の受付・患者であること。
// 状態の移り変わり（HZ-149）：訂正の下書き → 保存 → 確定 → 前の版は「訂正済み」として読める／破棄すると今の追記のまま。
// 失敗したとき：書き手でない、最新でない版、別の画面の下書き、取消済み、患者・受付の食い違い、理由が空、二度押し、応答がない。
import { cleanup, configure, fireEvent, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import {
  addendum, bare400, button, correcting, dialog, draftCard, expectAllWritesNameTheirOwnRecord, field, finalizedCard, focusNotOnBody, json, labQuote, must, newDraft, noButton, noDialog, noticeWithFocus, openExam, openHistory, original,
  originalCard, other, press, problem, reasonOf, settle, type, version, type Addendum, type Reply, type World,
} from './addendumTestkit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const oldRow = '診療の日時 2026/11/20 10:00 の記録'
const correct = 'この追記を訂正する'
const voidIt = 'この追記を取消にする'
const oldVersions = 'この追記の古い版を見る'
const toConfirm = '内容を確かめて訂正を確定する'
const confirmTitle = '追記の訂正を確定する'
const doConfirm = '訂正を確定する'
const check = '確定されたか確かめる'
const abandon = '入力を捨てて読み直す'

/** 画面H の場面：受付の違う記録が2行。古い行（元は第2版）に、第1版への自分の追記が2件と、別の医師の追記が1件。 */
const twoRows = (addenda?: Addendum[]): World => ({
  originals: [
    original('r-2', 'e-2', '2026-12-04T01:00:00Z', '新しい受付の訴え'),
    original('r-1', 'e-1', '2026-11-20T01:00:00Z', '古い受付の訴え', {
      versionNumber: 2,
      addenda: addenda ?? [addendum('a-1', { objective: '一件目の所見' }), addendum('a-2', { objective: '二件目の所見' }), addendum('a-3', { objective: '別の医師の所見' }, { author: other })],
    }),
  ],
})
/** 画面X の場面：この受付の記録1件に、追記が1件以上。 */
const oneRecord = (addenda: Addendum[], versionNumber = 1): World => ({ originals: [original('r-1', 'e-1', '2026-11-20T01:00:00Z', '架空の訴え', { versionNumber, addenda })] })
const second = (id: string) => addendum(id, {}, { versions: [version(id, 1, { objective: '第1版の所見' }), version(id, 2, { objective: '第2版の所見' })] })
const card = (id: string) => must(finalizedCard(id), `確定した追記 ${id}`)
const draft = (id: string) => must(draftCard(id), `追記 ${id} の下書き`)
const section = (id: string) => must(originalCard(id).querySelector<HTMLElement>('section.addenda'), `元の記録 ${id} の追記の節`)
/** a が b より前にある（b が a の中にあってもよい）。 */
const isBefore = (a: HTMLElement, b: HTMLElement) => (a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0

/** a-1 の訂正の下書きがあり、理由まで入った状態で、確定の窓を開く。 */
async function openConfirm(reason = '架空の理由：聞き取りの誤り', id = 'a-1'): Promise<HTMLElement> {
  type(reasonOf(id), reason)
  await press(button(draft(id), toConfirm))
  return dialog(confirmTitle)
}

describe('#658 訂正の入口（HZ-147・REQ-322。画面の設計 1節）', () => {
  it('HZ-147（画面H）：受付の違う2行で、古い行の1件目を訂正すると、その追記の最新の版・その行の受付・開いている患者で1回だけ送り、下書きはその追記のすぐ下に出る', async () => {
    const { server } = await openHistory(twoRows())
    await press(button(card('a-1'), correct))
    noDialog() // 確かめの窓を出さない
    const starts = server.posts(/\/corrections$/)
    expect(starts.map((c) => c.url)).toEqual(['/api/records/a-1/corrections'])
    // 元の記録の版（r-1-v2）でも、新しい行の受付（e-2）でもない
    expect(starts[0].body).toEqual({ requestId: expect.any(String), patientId: 'p-1', encounterId: 'e-1', baseVersionId: 'a-1-v1' })
    // 位置：直す追記の下、次の追記の上。ほかの行・ほかの追記には下書きが出ない
    expect(isBefore(card('a-1'), draft('a-1'))).toBe(true)
    expect(isBefore(draft('a-1'), card('a-2'))).toBe(true)
    expect(draftCard('a-2')).toBeNull()
    expect(originalCard('r-2').querySelector('.addendum-draft')).toBeNull()
    // HZ-149：追記の版と、元の記録の版を、言葉で分ける。元が後で訂正された注意も出す
    expect(within(draft('a-1')).getByRole('heading', { name: `追記の訂正の下書き（追記の第2版。今の追記は第1版のまま）：${oldRow} 第1版への追記` })).toBeTruthy()
    expect(draft('a-1').textContent).toContain('第1版に対して書いた追記です（今は第2版）')
    expect(draft('a-1').textContent).toContain('架空　太郎')
    expect(field('a-1', 'O').value).toBe('一件目の所見') // 今の版の写し
    // 今の追記は、まだ第1版のまま読める
    expect(card('a-1').textContent).toContain('一件目の所見')
    await waitFor(() => expect(document.activeElement).toBe(field('a-1', 'O'))) // 中身のある最初の欄
    expectAllWritesNameTheirOwnRecord(server)
  })

  it('HZ-147（画面X）：第2版の追記を訂正すると、元の記録の版でも古い版でもなく、追記の第2版を元に、開いた受付・患者で送る', async () => {
    const { server } = await openExam(oneRecord([second('a-1')]))
    await press(button(card('a-1'), correct))
    const starts = server.posts(/\/corrections$/)
    expect(starts.map((c) => c.url)).toEqual(['/api/records/a-1/corrections'])
    expect(starts[0].body).toEqual({ requestId: expect.any(String), patientId: 'p-1', encounterId: 'e-1', baseVersionId: 'a-1-v2' })
    expect(within(draft('a-1')).getByRole('heading', { name: '追記の訂正の下書き（追記の第3版。今の追記は第2版のまま）：記録1 第1版への追記' })).toBeTruthy()
    expect(field('a-1', 'O').value).toBe('第2版の所見')
    expect(isBefore(card('a-1'), draft('a-1'))).toBe(true)
  })

  it('権限：［この追記を訂正する］は書いた医師にだけ出す。別の医師の追記・取消した追記・書けない職種の画面には出さない', async () => {
    const voided = addendum('a-4', { objective: '取消した所見' }, { voiding: { voidedBy: addendum('x', {}).author, voidedAt: '2026-12-05T03:00:00Z', reason: '架空の理由' } })
    await openExam(oneRecord([addendum('a-1', { objective: '自分の所見' }), addendum('a-3', { objective: '別の医師の所見' }, { author: other }), voided]))
    expect(button(card('a-1'), correct)).toBeTruthy()
    noButton(card('a-3'), correct)
    noButton(must(finalizedCard('a-4'), '取消した追記'), correct)
    cleanup()
    await openHistory(twoRows(), { canWrite: false }) // 看護師・管理栄養士など
    for (const id of ['a-1', 'a-2', 'a-3']) noButton(card(id), correct)
  })

  it('状態：訂正の下書きがある追記には、訂正も取消も出さず、理由を文で出す。同じ元の［追記する］の場所にも文を出す', async () => {
    await openHistory(twoRows([correcting(addendum('a-1', { objective: '一件目の所見' }))]))
    noButton(card('a-1'), correct)
    noButton(card('a-1'), voidIt)
    expect(section('r-1').textContent).toContain('この追記の訂正の下書きを、下で書いています。訂正の下書きがあるため取消できません。取消すには、先に訂正の下書きを破棄してください')
    noButton(section('r-1'), '追記する')
    expect(section('r-1').textContent).toContain('追記の訂正の下書きを確定するか破棄すると、新しい追記を書けます')
    expect(button(section('r-2'), '追記する')).toBeTruthy() // 別の記録には影響しない
  })

  it('状態：同じ元に自分の別の下書きがある間は、訂正を始められず文を出す。取消は残す', async () => {
    await openHistory(twoRows([addendum('a-1', { objective: '一件目の所見' }), newDraft('a-9', { subjective: '書きかけ' })]))
    noButton(card('a-1'), correct)
    expect(card('a-1').textContent).toContain('この記録に、確定していないあなたの追記があります。確定するか破棄すると、この追記を訂正できます')
    expect(button(card('a-1'), voidIt)).toBeTruthy()
  })

  it('二重に送った：答えが返る前に2回押しても、送るのは1回', async () => {
    const { server } = await openHistory(twoRows())
    const b = button(card('a-1'), correct)
    fireEvent.click(b)
    fireEvent.click(b)
    await settle()
    expect(server.posts(/\/corrections$/)).toHaveLength(1)
  })

  it.each([
    ['届いた後に切れた', 'lost-after'],
    ['届く前に切れた', 'lost-before'],
    ['503', () => problem(503, 'commit-outcome-unknown')],
    ['符号のない 400', bare400],
  ] as const)('途中で止まった（%s）：「確かめられませんでした」と出し、もう一度押すと同じ requestId で送り、下書きは1つだけ', async (_, how) => {
    const { server } = await openHistory(twoRows())
    server.intercept = (c) => (c.url.endsWith('/corrections') ? (typeof how === 'string' ? how : how()) : undefined)
    await press(button(card('a-1'), correct))
    await noticeWithFocus(() => section('r-1'), '訂正を始められたかどうか確かめられませんでした。もう一度［この追記を訂正する］を押してください（同じ操作として送るので、下書きは二重にできません）。')
    server.intercept = null
    await press(button(card('a-1'), correct))
    const starts = server.posts(/\/corrections$/)
    expect(starts).toHaveLength(2)
    expect(starts[1].body).toEqual(starts[0].body)
    expect(draft('a-1')).toBeTruthy()
    expect(document.querySelectorAll('.addendum-draft')).toHaveLength(1)
  })

  it.each([
    ['403 not-record-author', 403, 'not-record-author', '追記を訂正できるのは、その追記を書いた医師だけです。'],
    ['409 record-voided', 409, 'record-voided', 'この追記は既に取消されています。一覧を読み直しました。'],
    ['409 record-context-mismatch', 409, 'record-context-mismatch', 'この画面は、開いている患者・受付と合いません。訂正を始めていません。受付一覧から開き直してください。'],
  ])('断られた（%s）：下書きを出さず、押した記録の追記の節に文を出してフォーカスを移す', async (_, status, code, text) => {
    const { server } = await openHistory(twoRows())
    server.intercept = (c) => (c.url.endsWith('/corrections') ? problem(status, code) : undefined)
    await press(button(card('a-1'), correct))
    await noticeWithFocus(() => section('r-1'), text)
    expect(document.querySelector('.addendum-draft')).toBeNull()
  })

  it('同時に別の画面で訂正していた（409 version-not-latest）：読み直した第2版を元に、もう一度押したときだけ訂正が始まる。見ていない版からは始まらない', async () => {
    const { server } = await openHistory(twoRows())
    must(server.find('a-1'), 'a-1').a.versions.push(version('a-1', 2, { objective: '別の画面で直した所見' }))
    await press(button(card('a-1'), correct))
    await noticeWithFocus(() => section('r-1'), 'この追記は、別の画面であなたが訂正しています。一覧を読み直しました。最新の内容を確かめてから、もう一度［この追記を訂正する］を押してください。')
    expect(draftCard('a-1')).toBeNull()
    expect(card('a-1').textContent).toContain('別の画面で直した所見')
    await press(button(card('a-1'), correct))
    expect(server.posts(/\/corrections$/).map((c) => c.body.baseVersionId)).toEqual(['a-1-v1', 'a-1-v2'])
    expect(field('a-1', 'O').value).toBe('別の画面で直した所見')
  })

  it('別の画面で訂正を始めていた（409 open-draft-exists）：読み直して、その下書きを出す', async () => {
    const { server } = await openHistory(twoRows())
    const { a } = must(server.find('a-1'), 'a-1')
    Object.assign(a, correcting(a, { soap: { subjective: '', objective: '別の画面の書きかけ', assessment: '', plan: '' } }))
    await press(button(card('a-1'), correct))
    await waitFor(() => expect(section('r-1').textContent).toContain('この追記には、別の画面であなたが始めた訂正の下書きがあります。下に出ている下書きに書いてください。'))
    expect(field('a-1', 'O').value).toBe('別の画面の書きかけ')
    await focusNotOnBody()
  })
})

describe('#658 訂正の下書きと理由（REQ-322・REQ-321 の3。画面の設計 2節）', () => {
  it('入力が不正：理由が空・全角の空白だけの間は確定へ進めず、理由を文で出す。下書きの保存はできる', async () => {
    const { server } = await openHistory(twoRows([correcting(addendum('a-1', { objective: '一件目の所見' }))]))
    expect(draft('a-1').textContent).toContain('訂正を確定するには理由が要ります（何を、なぜ直したか）')
    for (const blank of ['', '　', ' \n　']) {
      type(reasonOf('a-1'), blank)
      expect(button(draft('a-1'), toConfirm).disabled).toBe(true)
      expect(draft('a-1').textContent).toContain('訂正の理由が空のため、確定できません')
    }
    type(reasonOf('a-1'), '')
    type(field('a-1', 'O'), '直した所見')
    await press(button(draft('a-1'), '下書きを保存する'))
    expect(server.posts(/\/draft$/)).toHaveLength(1)
    expect(server.posts(/\/finalize$/)).toHaveLength(0)
    type(reasonOf('a-1'), '架空の理由')
    expect(button(draft('a-1'), toConfirm).disabled).toBe(false)
    expect(draft('a-1').textContent).not.toContain('訂正の理由が空のため、確定できません')
  })

  it('理由だけの変更も保存でき、本文の患者・受付・revision が正しく、読み直しても理由が残る。書きかけにも数える', async () => {
    const world = twoRows([correcting(addendum('a-1', { objective: '一件目の所見' }))])
    const { server, dirty } = await openHistory(world)
    type(reasonOf('a-1'), '架空の理由：聞き取りの誤り')
    await settle()
    expect(dirty.at(-1)).toBe(true)
    await press(button(draft('a-1'), '下書きを保存する'))
    const [save] = server.posts(/\/draft$/)
    expect(save.url).toBe('/api/records/a-1/draft')
    expect(save.body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', expectedRevision: 1, objective: '一件目の所見', correctionReason: '架空の理由：聞き取りの誤り' })
    expect(save.body).not.toHaveProperty('clinicalAt') // 追記の日時は変えられない（6.2）
    expect(save.body).not.toHaveProperty('quotations') // 引用を変えない
    expect(dirty.at(-1)).toBe(false)
    cleanup()
    await openHistory(world)
    expect(reasonOf('a-1').value).toBe('架空の理由：聞き取りの誤り')
  })

  it('今の版と違う欄だけに「（変更あり）」が付き、戻すと消える', async () => {
    await openHistory(twoRows([correcting(addendum('a-1', { subjective: '訴え', objective: '所見' }))]))
    const box = (f: 'S' | 'O') => must(field('a-1', f).closest('.soap-box'), '欄').textContent
    expect(draft('a-1').textContent).not.toContain('（変更あり）')
    type(field('a-1', 'O'), '直した所見')
    expect(box('O')).toContain('（変更あり）')
    expect(box('S')).not.toContain('（変更あり）')
    type(field('a-1', 'O'), '所見')
    expect(draft('a-1').textContent).not.toContain('（変更あり）')
  })
})

describe('#658 訂正の確定（HZ-149・REQ-322 の3。画面の設計 2節）', () => {
  it('窓に、患者・元の版・追記の前と後の版・理由の全文・空にした欄・変えた欄が出て、確定すると第2版になり、元の記録と別の追記は変わらない', async () => {
    const { server } = await openHistory(twoRows([correcting(addendum('a-1', { subjective: '消す訴え', objective: '一件目の所見' })), addendum('a-2', { objective: '二件目の所見' })]))
    type(field('a-1', 'S'), '')
    type(field('a-1', 'O'), '直した所見')
    const reason = `架空の理由：${'あ'.repeat(480)}おわり`
    const d = await openConfirm(reason)
    expect(d.textContent).toContain('0012340')
    expect(d.textContent).toContain('架空　太郎')
    expect(d.textContent).toContain(`${oldRow} 第1版への追記`)
    expect(d.textContent).toContain('追記の第1版 → 第2版（第1版は「訂正済み」として残り、書き換えられません）')
    expect(d.textContent).toContain('第1版に対して書いた追記です（今は第2版）')
    expect(d.textContent).toContain('元の記録の中身と確定日時、受付の状態は変わりません。')
    const content = within(d).getByRole('region')
    expect(content.textContent).toContain(`訂正の理由：${reason}`) // スクロールする区画の中（V-07）
    expect(content.textContent).toContain('直した所見')
    expect(content.textContent).toContain('（空）') // 消したことが分かる
    expect(content.textContent?.match(/（変更あり）/g)).toHaveLength(2) // S と O だけ
    expect(content.textContent).not.toContain('4欄は今の版と同じです')
    await waitFor(() => expect(document.activeElement).toBe(within(d).getByRole('heading', { name: confirmTitle })))

    await press(button(d, doConfirm))
    const [save] = server.posts(/\/draft$/)
    const [fin] = server.posts(/\/finalize$/)
    expect(save.body).toMatchObject({ expectedRevision: 1, subjective: '', objective: '直した所見', correctionReason: reason })
    expect(fin.url).toBe('/api/records/a-1/finalize')
    expect(fin.body).toEqual({ requestId: expect.any(String), patientId: 'p-1', encounterId: 'e-1', versionNumber: 2, attemptNumber: 1, expectedRevision: 2 }) // 窓に出した内容の revision
    await noticeWithFocus(() => section('r-1'), `${oldRow}への追記を訂正しました（第2版）。前の版は［この追記の古い版を見る］で読めます。`)
    noDialog()
    expect(draftCard('a-1')).toBeNull()
    expect(card('a-1').textContent).toContain('追記・訂正あり（第2版。')
    expect(card('a-1').textContent).toContain('直した所見')
    expect(card('a-2').textContent).toContain('二件目の所見')
    expect(section('r-1').textContent).toContain('追記あり（2件）') // 訂正しても件数は増えない
    expect(originalCard('r-1').textContent).toContain('古い受付の訴え')
    expectAllWritesNameTheirOwnRecord(server)
  })

  it('4欄を変えていなければ「4欄は今の版と同じです」と出す（止めない）', async () => {
    await openHistory(twoRows([correcting(addendum('a-1', { objective: '一件目の所見' }))]))
    const d = await openConfirm()
    expect(d.textContent).toContain('4欄は今の版と同じです')
    expect(d.textContent).not.toContain('（変更あり）')
    expect(button(d, doConfirm).disabled).toBe(false)
  })

  it('二重に送った：［訂正を確定する］を続けて押しても、送るのは1回', async () => {
    const { server } = await openHistory(twoRows([correcting(addendum('a-1', { objective: '一件目の所見' }))]))
    const b = button(await openConfirm(), doConfirm)
    fireEvent.click(b)
    fireEvent.click(b)
    await settle()
    expect(server.posts(/\/finalize$/)).toHaveLength(1)
    expect(must(server.find('a-1'), 'a-1').a.versions).toHaveLength(2)
  })

  it('破棄：今の追記はそのまま残ると窓に出し、その下書きの版・試み・revision で送る。破棄した後は、もう一度訂正を始められる', async () => {
    const { server } = await openHistory(twoRows([correcting(second('a-1'), { revision: 4 })]))
    noButton(draft('a-1'), '追記の下書きを破棄する')
    await press(button(draft('a-1'), '訂正の下書きを破棄する'))
    const d = await dialog(/破棄/)
    expect(d.textContent).toContain('今の追記（第2版）はそのまま残ります')
    type(within(d).getByLabelText(/破棄の理由/), '架空の理由：訂正は要らなかった')
    await press(button(d, '破棄する'))
    expect(server.posts(/\/discard$/).map((c) => [c.url, c.body])).toEqual([
      ['/api/records/a-1/discard', { patientId: 'p-1', encounterId: 'e-1', versionNumber: 3, attemptNumber: 1, expectedRevision: 4, reason: '架空の理由：訂正は要らなかった' }],
    ])
    await noticeWithFocus(() => section('r-1'), '訂正の下書きを破棄しました。今の追記は第2版のままです。')
    expect(draftCard('a-1')).toBeNull()
    expect(card('a-1').textContent).toContain('第2版の所見')
    await press(button(card('a-1'), correct))
    expect(server.posts(/\/corrections$/)[0].body.baseVersionId).toBe('a-1-v2')
    expect(draft('a-1')).toBeTruthy()
  })

  it('新しい追記の確定・破棄でも、済んだことを追記の節に出してフォーカスを移す', async () => {
    const world = twoRows([newDraft('a-9', { subjective: '電話で聞いた情報' })])
    await openHistory(world)
    await press(button(draft('a-9'), '確定へ進む'))
    await press(button(await dialog('追記を確定する'), '確定する'))
    await noticeWithFocus(() => section('r-1'), `${oldRow}への追記を確定しました。`)
    cleanup()
    await openHistory(twoRows([newDraft('a-9', { subjective: '電話で聞いた情報' })]))
    await press(button(draft('a-9'), '追記の下書きを破棄する'))
    const d = await dialog('追記の下書きを破棄する')
    type(within(d).getByLabelText(/破棄の理由/), '架空の理由')
    await press(button(d, '破棄する'))
    await noticeWithFocus(() => section('r-1'), '追記の下書きを破棄しました。')
  })
})

describe('#658 訂正の下書きの失敗と競合（画面の設計 4節）', () => {
  const ready = () => twoRows([correcting(addendum('a-1', { objective: '一件目の所見' }))])

  it('別の画面で保存していた（409 draft-revision-conflict）：入力と理由を残し、［入力を捨てて読み直す］を押したときだけ別の画面の内容に替わる。上書きしない', async () => {
    const { server } = await openHistory(ready())
    noButton(document.body, abandon) // 知らせの中だけに置く
    type(field('a-1', 'O'), 'この画面の所見')
    type(reasonOf('a-1'), 'この画面の理由')
    const d = must(must(server.find('a-1'), 'a-1').a.draft, '下書き')
    d.soap.objective = '別の画面の所見'
    d.revision = 7
    await press(button(draft('a-1'), '下書きを保存する'))
    await noticeWithFocus(() => draft('a-1'), 'この下書きは、あなたが別の画面で保存しています。いま書いた内容は、この欄に残っています。要る文を写してから、［入力を捨てて読み直す］を押してください。')
    expect(field('a-1', 'O').value).toBe('この画面の所見')
    expect(reasonOf('a-1').value).toBe('この画面の理由')
    await press(button(draft('a-1'), abandon))
    await waitFor(() => expect(field('a-1', 'O').value).toBe('別の画面の所見'))
    expect(must(server.find('a-1'), 'a-1').a.draft?.revision).toBe(7)
    await focusNotOnBody()
  })

  it.each([
    ['draft-discarded', 'この下書きは、別の画面で破棄されています'],
    ['draft-already-finalized', 'この下書きは、別の画面で確定されています'],
    ['record-voided', 'この追記は、別の画面で取消されています'],
  ])('下書きがもう生きていない（409 %s）：入力を写せる形で残し、もう保存できないと出す', async (code, text) => {
    const { server } = await openHistory(ready())
    type(field('a-1', 'O'), 'この画面の所見')
    type(reasonOf('a-1'), 'この画面の理由')
    server.intercept = (c) => (c.url.endsWith('/draft') ? problem(409, code) : undefined)
    await press(button(draft('a-1'), '下書きを保存する'))
    await noticeWithFocus(() => draft('a-1'), text)
    expect(draft('a-1').textContent).toContain('この入力は、もう保存できません。要る文を写してから、［入力を捨てて読み直す］を押してください。')
    expect(field('a-1', 'O').value).toBe('この画面の所見')
    expect(field('a-1', 'O').readOnly).toBe(true) // 選んで写せる（disabled にしない）
    expect(field('a-1', 'O').disabled).toBe(false)
    expect(reasonOf('a-1').value).toBe('この画面の理由')
    expect(button(draft('a-1'), abandon)).toBeTruthy()
  })

  it('確定で理由が要ると断られた（400 correction-reason-required）：窓を閉じ、理由の欄の近くに出してフォーカスを欄に置く', async () => {
    const { server } = await openHistory(ready())
    const d = await openConfirm()
    server.intercept = (c) => (c.url.endsWith('/finalize') ? problem(400, 'correction-reason-required') : undefined)
    await press(button(d, doConfirm))
    noDialog()
    expect(draft('a-1').textContent).toContain('訂正の理由を入れてください')
    await waitFor(() => expect(document.activeElement).toBe(reasonOf('a-1')))
  })

  const unknownText = '確定できたかどうか確かめられませんでした。［確定されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には確定しません）。'

  it.each([
    ['届いた後に切れた', 'lost-after'],
    ['届く前に切れた', 'lost-before'],
    ['503', () => problem(503, 'commit-outcome-unknown')],
  ] as const)('途中で止まった（%s）：窓を残して結果が分からないと出し、同じ requestId・同じ revision で確かめ直すと、第2版が1つだけできる', async (_, how) => {
    const { server } = await openHistory(ready())
    const d = await openConfirm()
    server.intercept = (c): Reply => (c.url.endsWith('/finalize') ? (typeof how === 'string' ? how : how()) : undefined)
    await press(button(d, doConfirm))
    const still = await dialog(confirmTitle)
    expect(still.textContent).toContain(unknownText)
    expect(still.textContent).toContain('架空　太郎')
    noButton(still, doConfirm)
    server.intercept = null
    await press(button(still, check))
    const sent = server.posts(/\/finalize$/)
    expect(sent).toHaveLength(2)
    expect(sent[1].body).toEqual(sent[0].body)
    expect(must(server.find('a-1'), 'a-1').a.versions.map((v) => v.versionNumber)).toEqual([1, 2])
    await noticeWithFocus(() => section('r-1'), 'への追記を訂正しました（第2版）。')
  })

  it('途中で止まった後の［やめる］：一覧を読み直し、サーバーで済んでいた確定を実際の状態で出す', async () => {
    const { server } = await openHistory(ready())
    const d = await openConfirm()
    server.intercept = (c): Reply => (c.url.endsWith('/finalize') ? 'lost-after' : undefined)
    await press(button(d, doConfirm))
    const reads = server.reads()
    await press(button(await dialog(confirmTitle), 'やめる'))
    expect(server.reads()).toBe(reads + 1)
    expect(card('a-1').textContent).toContain('追記・訂正あり（第2版。')
    expect(draftCard('a-1')).toBeNull()
    await focusNotOnBody()
  })

  it.each([
    ['符号のない 400', bare400],
    ['403', () => problem(403, 'forbidden')],
    ['404', () => json({}, 404)],
    ['409 draft-already-finalized', () => problem(409, 'draft-already-finalized')],
  ])('途中で止まった後の確かめ直しが断られた（%s）：1回目が済んでいるかもしれないので「確定していません」と言い切らない', async (label, how) => {
    const { server } = await openHistory(ready())
    const d = await openConfirm()
    server.intercept = (c): Reply => (c.url.endsWith('/finalize') ? 'lost-after' : undefined)
    await press(button(d, doConfirm))
    server.intercept = (c): Reply => (c.url.endsWith('/finalize') ? how() : undefined)
    await press(button(await dialog(confirmTitle), check))
    const shown = document.body.textContent ?? ''
    expect(shown).not.toMatch(/確定していません|確定できませんでした|権限がありません/)
    if (label === '409 draft-already-finalized') expect(shown).toMatch(/確定されています|確定できたかどうか/)
    else expect(shown).toContain('確定できたかどうか分かりません。一覧を読み直して確かめてください。')
    expect(server.posts(/\/finalize$/)[1].body).toEqual(server.posts(/\/finalize$/)[0].body)
  })

  it.each([['lost-after'], ['lost-before']] as const)('追記の取消の応答がない（%s）：窓と理由を残し、同じ requestId・同じ理由で送り直す。「取消できませんでした」と言い切らない', async (how) => {
    const { server } = await openHistory(twoRows())
    await press(button(card('a-1'), voidIt))
    const d = await dialog('追記を取消にする')
    type(within(d).getByLabelText(/取消の理由/), '架空の理由：別の記録への追記')
    server.intercept = (c): Reply => (c.url.endsWith('/void') ? how : undefined)
    await press(button(d, '取消にする'))
    const still = await dialog('追記を取消にする')
    expect(still.textContent).toContain('確かめられませんでした')
    expect(document.body.textContent).not.toContain('取消できませんでした')
    server.intercept = null
    await press(button(still, 'もう一度送って確かめる'))
    const sent = server.posts(/\/void$/)
    expect(sent).toHaveLength(2)
    expect(sent[1].body).toEqual(sent[0].body)
    expect(sent[0].body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', versionId: 'a-1-v1', reason: '架空の理由：別の記録への追記' })
    expect(finalizedCard('a-1')).toBeNull() // 既定では取消した追記を出さない
    expect(section('r-1').textContent).toContain('取消した追記が1件あります')
  })
})

describe('#658 ［この追記の古い版を見る］（REQ-324。画面の設計 3節）', () => {
  it('第2版以降の追記にだけ、書き手でない職員にも出す。その追記の版の一覧を開き、古い版の中身と理由が読め、［閉じる］で押したボタンへ戻る', async () => {
    const { server } = await openHistory(twoRows([second('a-1'), addendum('a-2', { objective: '二件目の所見' })]), { canWrite: false })
    noButton(card('a-2'), oldVersions)
    await press(button(card('a-1'), oldVersions))
    expect(server.calls.filter((c) => /\/versions/.test(c.url)).map((c) => c.url)).toEqual(['/api/records/a-1/versions'])
    const panel = must(section('r-1').querySelector<HTMLElement>('.versions-panel'), '版の一覧')
    expect(panel.textContent).toContain('版の一覧：追記（書いた職員：架空 一郎）')
    expect(panel.textContent).toContain('訂正済み（第2版に置き換え）')
    expect(panel.textContent).toContain('架空の理由：第2版')
    expect(isBefore(panel, card('a-2'))).toBe(true) // その追記の直下
    await press(within(panel).getAllByRole<HTMLButtonElement>('button', { name: 'この版を開く' })[0])
    expect(panel.textContent).toContain('第1版の所見')
    await press(button(panel, '閉じる'))
    expect(document.activeElement).toBe(button(card('a-1'), oldVersions))
  })

  it('HZ-147：版の一覧の応答が別の患者のものなら、中身を出さない', async () => {
    const { server } = await openHistory(twoRows([second('a-1')]))
    server.intercept = (c) =>
      c.url === '/api/records/a-1/versions' ? json({ patientId: 'p-2', recordId: 'a-1', author: other, voiding: null, versions: [{ versionId: 'x', versionNumber: 1, status: 'current', supersededByVersionId: null, finalizedAt: '2026-12-05T01:00:00Z', finalizedBy: other, correctionReason: '別の患者の理由', clinicalAt: '2026-12-05T01:00:00Z' }] }) : undefined
    await press(button(card('a-1'), oldVersions))
    expect(document.body.textContent).toContain('開いている患者の記録ではありません')
    expect(document.body.textContent).not.toContain('別の患者の理由')
  })

  it('取消した追記でも、第2版以降なら古い版を読める（画面X の「取消した追記」の中）', async () => {
    const a = { ...second('a-1'), voiding: { voidedBy: second('x').author, voidedAt: '2026-12-05T03:00:00Z', reason: '架空の理由：取消' } }
    await openExam(oneRecord([a]))
    const voided = must(document.querySelector<HTMLElement>('details.addenda-voided'), '取消した追記')
    expect(button(voided, oldVersions)).toBeTruthy()
  })
})

describe('#658 追記の引用（HZ-148・HZ-528。画面の設計 5節。読むだけ）', () => {
  const ok = labQuote('1', 'HbA1c（NGSP）', '7.40')
  const gone = labQuote('2', 'LDLコレステロール', '112', { unit: 'mg/dL', sourceState: 'withdrawn', position: 2 })
  /** O が空で、引用だけがある追記。 */
  const quoted = (id: string, q = [ok, gone]) => addendum(id, {}, { versions: [version(id, 1, { subjective: '電話の訴え' }, q)] })
  const withdrawnText = 'この患者の結果として取り消された検査結果です。'

  it('画面X：O の文が空でも、確定した追記の引用を O の見出しの下に値と印つきで出す。取消した追記の中身にも出す。引用のない追記には出さない', async () => {
    const voided = { ...quoted('a-2', [labQuote('3', 'クレアチニン', '0.91')]), voiding: { voidedBy: other, voidedAt: '2026-12-05T03:00:00Z', reason: '架空の理由' } }
    await openExam(oneRecord([quoted('a-1'), voided, addendum('a-3', { subjective: '引用のない追記' })]))
    const a1 = card('a-1')
    const heading = within(a1).getByRole('heading', { name: 'O（診察・検査で分かったこと）' })
    const group = within(a1).getByRole('group', { name: 'O欄に引用した値' })
    expect(isBefore(heading, group)).toBe(true)
    expect(group.textContent).toContain('HbA1c（NGSP） 7.40 %')
    expect(group.textContent).toContain('LDLコレステロール 112 mg/dL')
    expect(group.textContent).toContain(withdrawnText)
    expect(card('a-3').textContent).not.toContain('引用した値')
    const a2 = must(finalizedCard('a-2'), '取消した追記')
    await press(button(a2, '取消した内容を開く'))
    expect(a2.textContent).toContain('クレアチニン 0.91')
  })

  it('画面H：追記の中に件数と「出所の確かめが要る引用あり」を出し、元の記録の件数に足さない。［引用した値を見る］で値を読める', async () => {
    const world = twoRows([quoted('a-1'), addendum('a-2', { objective: '二件目の所見' })])
    world.originals[1].quotations = [labQuote('9', '総蛋白', '7.1')]
    const { server } = await openHistory(world)
    expect(card('a-1').textContent).toContain('引用 2件')
    expect(card('a-1').textContent).toContain('出所の確かめが要る引用あり')
    expect(card('a-2').textContent).not.toContain('引用')
    expect(originalCard('r-1').textContent).toContain('引用 1件')
    expect(document.body.textContent).not.toContain('引用 3件')
    await press(button(card('a-1'), '引用した値を見る'))
    await press(within(section('r-1')).getByRole<HTMLButtonElement>('button', { name: 'この版を開く' }))
    expect(server.calls.at(-1)?.url).toBe('/api/records/a-1/versions/a-1-v1')
    expect(section('r-1').textContent).toContain('HbA1c（NGSP） 7.40 %')
    expect(section('r-1').textContent).toContain(withdrawnText)
  })

  it('訂正の下書き（画面H）：引き継ぐ引用の件数を出し、足す・外す操作は出さない。何も変えていなくても保存して、その応答の値を窓に全部出す', async () => {
    const { server } = await openHistory(twoRows([correcting(quoted('a-1', [ok]), { reason: '架空の理由', revision: 3 })]))
    expect(draft('a-1').textContent).toContain('引用した値 1件（前の版から引き継ぎます。追記の画面では、引用を足す・外すことはできません）')
    expect(within(draft('a-1')).queryByRole('button', { name: /外す|引用し直す|O欄に引用/ })).toBeNull()
    await press(button(draft('a-1'), toConfirm))
    const d = await dialog(confirmTitle)
    expect(server.posts(/\/draft$/)).toHaveLength(1)
    expect(within(d).getByRole('group', { name: 'O欄に引用した値' }).textContent).toContain('HbA1c（NGSP） 7.40 %')
    await press(button(d, doConfirm))
    expect(server.posts(/\/finalize$/)[0].body.expectedRevision).toBe(4)
    expect(must(server.find('a-1'), 'a-1').a.versions).toHaveLength(2)
  })

  it('HZ-528：取り消された検査結果の引用が保存の応答で分かれば、窓を開いた時点から確定できず、とれる道を出す', async () => {
    const { server } = await openHistory(twoRows([correcting(quoted('a-1'), { reason: '架空の理由' })]))
    await press(button(draft('a-1'), toConfirm))
    const d = await dialog(confirmTitle)
    expect(d.textContent).toContain(withdrawnText)
    expect(d.textContent).toContain('追記の画面では引用を外せません。訂正の下書きを破棄し、この追記を取消してから、正しい内容で新しく追記してください。')
    expect(button(d, doConfirm).disabled).toBe(true)
    expect(server.posts(/\/finalize$/)).toHaveLength(0)
  })

  it.each([
    ['quotation-source-changed', 409, '引用した値が、引用した後に訂正または取消されているため、この訂正は確定できません。追記の画面では引用を外せません。訂正の下書きを破棄し、この追記を取消してから、正しい内容で新しく追記してください。', true],
    ['quotation-source-not-of-patient', 409, 'この患者のものでない値が引用されているため、確定できません。', true],
    ['quotation-source-unreadable', 503, '引用した値の出所を確かめられなかったため、確定していません。時間をおいて、もう一度［訂正を確定する］を押してください。', false],
  ])('確定を引用で断られた（%s %d）：窓の中に理由を出し、「結果が分からない」にしない', async (code, status, text, stopped) => {
    const { server } = await openHistory(twoRows([correcting(quoted('a-1', [ok]), { reason: '架空の理由' })]))
    await press(button(draft('a-1'), toConfirm))
    server.intercept = (c) => (c.url.endsWith('/finalize') ? problem(status, code, { items: [{ quotationId: 'q-1', state: 'withdrawn', currentSourceId: null }] }) : undefined)
    await press(button(await dialog(confirmTitle), doConfirm))
    const d = await dialog(confirmTitle)
    expect(d.textContent).toContain(text)
    noButton(d, check)
    expect(button(d, doConfirm).disabled).toBe(stopped)
    if (code === 'quotation-source-changed') expect(d.textContent).toContain(withdrawnText) // 窓の並びに 14.7 の印
    if (code === 'quotation-source-not-of-patient') expect(d.textContent).toContain('訂正の下書きを破棄し、この追記を取消して')
  })
})
