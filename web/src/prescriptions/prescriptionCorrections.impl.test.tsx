// #1071：処方の訂正・取消の画面の、受入テスト（*.issue1071.test.tsx）にない振る舞いの試験（docs/specs/prescriptions-ui.md 14.18 の「実装で決めたこと」）。
// 架空の患者・職員・薬だけを使う。偽のサーバーと操作は、受入テストの部品（correctionKit.test.tsx）を使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import {
  isFinalize, json, lost, type Call, type World,
  buttonIn, cancelRx, correctionReasonBox, disabled, disease, draft, drugX, encounterJson, expectIn, expectNotIn, focused, isDiscard, isOpenList, isRxList, isSave, line, drugZ, nav, noButton, noDialog, NOW, openCorrectionConfirm, openReception, openRx,
  p1, panel, problem, record, rx, screenText, seen, sendCancel, sendCorrection, serve, settle, show, squeeze, reasonBox, ver, visit, world, YESTERDAY,
} from './correctionKit.test'
import { PrescriptionPanel } from './PrescriptionPanel'

configure({ asyncUtilTimeout: 5000 })
beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(NOW)
})
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

describe('REQ-405 #1071 別の画面で先に確定されていた（409 draft-already-finalized）', () => {
  it.each(['保存', '確定'])('訂正の%sが断られたら、既に確定されていることを出し、第2版のカードに替わり、「処方は第1版のままです」を残さない', async (op) => {
    const w = world({ rxs: [rx(p1, undefined, { draft: draft(2) })] })
    serve(w)
    show()
    await openRx()
    expect(screenText()).toContain('今の処方は第1版のままです')
    w.hooks.push({
      when: op === '保存' ? isSave : (c) => c.path.endsWith('/finalize'),
      reply: () => {
        w.rxs[0].versions.push(ver('rx-p-1', 2))
        w.rxs[0].draft = null
        return problem(409, 'draft-already-finalized')
      },
    })
    if (op === '保存') {
      fireEvent.change(correctionReasonBox(panel()), { target: { value: '架空の理由：書き換えた' } })
      fireEvent.click(within(panel()).getByRole('button', { name: '下書きを保存する' }))
    } else sendCorrection(await openCorrectionConfirm())
    await seen('この処方は、既に確定されています')
    await waitFor(() => expectIn(panel(), '訂正あり（第2版'))
    expect(screenText()).not.toContain('処方は第1版のままです')
    expect(screenText()).not.toContain('の訂正を確定しました')
  })
})

const closedCard = () => within(panel()).getByRole('article', { name: /^もう保存できない/ })
const unsavedLine = () => panel().querySelector<HTMLElement>('[data-rx-unsaved]')
const WRITTEN = '架空の理由：断られる前に書いた理由'
/** 理由を書き換えて［下書きを保存する］を押す（自動の保存を待たない）。 */
function writeAndSave(reason = WRITTEN) {
  fireEvent.change(correctionReasonBox(panel()), { target: { value: reason } })
  fireEvent.click(within(panel()).getByRole('button', { name: '下書きを保存する' }))
}

describe('REQ-405 #1071 別の画面で下書きが入れ替わった後に、古い下書きのカードを今の処方の表示に残さない（14.10。HZ-136・HZ-139・HZ-141）', () => {
  /** 別の画面で起きたこと。確定された第2版と、続きの下書き。 */
  const nowSecond = (w: World, next: ReturnType<typeof draft> | null) => {
    w.rxs[0].versions.push(ver('rx-p-1', 2))
    w.rxs[0].draft = next
  }
  /** 断られた後にどの場合でも成り立つこと：古い版を「今の処方」と書かない、書いた文は読める、古い下書きをもう送らない。 */
  async function settled(calls: Call[]) {
    await waitFor(() => closedCard())
    expect(screenText()).not.toContain('処方は第1版のままです')
    expect(screenText()).not.toContain('保存しています…')
    expectIn(closedCard(), '今の処方は第2版です。')
    expect(within(closedCard()).queryByRole('button', { name: '下書きを保存する' })).toBeNull()
    const sent = calls.filter(isSave).length
    await settle(3500)
    expect(calls.filter(isSave)).toHaveLength(sent)
  }

  it('第2版が確定し、第3版の訂正の下書きがある：保存が 409 draft-already-finalized で断られたら、今の処方は第2版と書き、第3版の下書きのカードを出し、書いた理由は「もう保存できない」カードで読める。閉じても第3版の下書きは残る', async () => {
    const w = world({ rxs: [rx(p1, undefined, { draft: draft(2) })] })
    const calls = serve(w)
    show()
    await openRx()
    w.hooks.push({ when: isSave, reply: () => { nowSecond(w, draft(3, { reason: '架空の理由：第3版' })); return problem(409, 'draft-already-finalized') } })
    writeAndSave()
    await seen('この処方は、既に確定されています（別の画面で確定した可能性があります）。今の処方は第2版です。')
    await settled(calls)
    const live = panel().querySelector<HTMLElement>('[data-rx-card="rx-p-1"]')!
    expectIn(live, '訂正の下書き（第3版。元：第2版）')
    expect(correctionReasonBox(live).value).toBe('架空の理由：第3版')
    expect(correctionReasonBox(closedCard()).value).toBe(WRITTEN)
    // 今の下書きのカードが上、もう保存できないカードがその下
    expect(live.compareDocumentPosition(closedCard()) & Node.DOCUMENT_POSITION_FOLLOWING).not.toBe(0)
    fireEvent.change(correctionReasonBox(live), { target: { value: '架空の理由：第3版の続き' } })
    fireEvent.click(within(closedCard()).getByRole('button', { name: '書いた内容を閉じて読み直す' }))
    await waitFor(() => expect(within(panel()).queryByRole('article', { name: /^もう保存できない/ })).toBeNull())
    expect(correctionReasonBox(panel()).value).toBe('架空の理由：第3版の続き')
    await waitFor(() => expectIn(focused(), '訂正の下書き（第3版'))
  }, 15000)

  it('破棄されて作り直された下書きが第2版として確定している：保存が 409 draft-discarded で断られたら、破棄されていることと今の処方が第2版であることを書き、第2版のカードを出す', async () => {
    const w = world({ rxs: [rx(p1, undefined, { draft: draft(2) })] })
    const calls = serve(w)
    show()
    await openRx()
    w.hooks.push({ when: isSave, reply: () => { nowSecond(w, null); return problem(409, 'draft-discarded') } })
    writeAndSave()
    await seen('この下書きは、別の画面で破棄されています。今の処方は第2版です。')
    await settled(calls)
    expectIn(panel().querySelector<HTMLElement>('[data-rx-card="rx-p-1"]')!, '訂正あり（第2版')
    expect(correctionReasonBox(closedCard()).value).toBe(WRITTEN)
  }, 15000)

  it('二度目の破棄が 200 になる間に第2版が確定していた：完了の文に、今の処方が第2版であることを書く', async () => {
    const w = world({ rxs: [rx(p1, undefined, { draft: draft(2) })] })
    serve(w)
    show()
    await openRx()
    w.hooks.push({ when: isDiscard, reply: (go) => { const r = go(); nowSecond(w, null); return r } })
    fireEvent.click(within(panel()).getByRole('button', { name: '訂正の下書きを破棄する' }))
    fireEvent.click(buttonIn(await screen.findByRole('dialog', { name: '訂正の下書きを破棄する' }), '破棄する'))
    await seen('訂正の下書きを破棄しました（10:45）。今の処方は第2版です。')
    expect(screenText()).not.toContain('処方は第1版のままです')
    await waitFor(() => expectIn(focused(), '訂正の下書きを破棄しました'))
  })

  it('新しい処方の下書き（版1）が別の画面で確定し、訂正が始まっている：断られた版1の下書きを「下書き」に数えず、今の処方の下に読むだけで残す', async () => {
    const w = world({ rxs: [rx(p1, undefined, { versions: [], draft: draft(1) })] })
    const calls = serve(w)
    show()
    await openRx()
    expect(await screen.findByRole('tab', { name: /^処方（下書き 1/ })).toBeTruthy() // 件数は描画の後の効果で届く
    w.hooks.push({ when: isSave, reply: () => { w.rxs[0].versions.push(ver('rx-p-1', 1)); w.rxs[0].draft = draft(2); return problem(409, 'draft-already-finalized') } })
    fireEvent.change(within(panel()).getAllByRole('textbox', { name: '量' })[0], { target: { value: '7' } })
    fireEvent.click(within(panel()).getByRole('button', { name: '下書きを保存する' }))
    await seen('この処方は、既に確定されています')
    await waitFor(() => closedCard())
    expect(await screen.findByRole('tab', { name: /^処方（下書き 0/ })).toBeTruthy() // 件数は描画の後の効果で届く
    expectIn(panel(), '訂正の下書き（第2版。元：第1版）')
    expectIn(closedCard(), '今の処方は第1版です。')
    expect(within(closedCard()).getAllByRole<HTMLInputElement>('textbox', { name: '量' })[0].value).toBe('7')
    expect(calls.filter(isSave)).toHaveLength(1)
  })

  it('確定の結果が分からない間に第3版の訂正が始まっていた：確かめ直しが 200 なら、第3版の下書きのカードに替わり、次の保存は第3版を指す', async () => {
    const w = world({ rxs: [rx(p1, undefined, { draft: draft(2) })] })
    w.hooks.push({ when: isFinalize, reply: (go) => { go(); return lost() } })
    const calls = serve(w)
    show()
    await openRx()
    sendCorrection(await openCorrectionConfirm())
    const again = await screen.findByRole('button', { name: '確定されたか確かめる' })
    w.rxs[0].draft = draft(3, { reason: '架空の理由：第3版' })
    fireEvent.click(again)
    await seen('の訂正を確定しました')
    await waitFor(() => expectIn(panel(), '訂正の下書き（第3版。元：第2版）'))
    expect(screenText()).not.toContain('今の処方は第1版のままです')
    expect(within(panel()).queryByRole('article', { name: /^もう保存できない/ })).toBeNull()
    writeAndSave('架空の理由：第3版の続き')
    await waitFor(() => expect(calls.filter(isSave)).toHaveLength(1))
    expect(calls.filter(isSave)[0].body).toMatchObject({ versionNumber: 3, attemptNumber: 1 })
  })

  it('［内容を確かめて訂正を確定する］を押したら下書きがなくなっていた：窓を開かず、この下書きがもうないことと、今の処方が第2版であることを書く', async () => {
    const w = world({ rxs: [rx(p1, undefined, { draft: draft(2) })] })
    const calls = serve(w)
    show()
    await openRx()
    nowSecond(w, null)
    fireEvent.click(within(panel()).getByRole('button', { name: '内容を確かめて訂正を確定する' }))
    await seen('確定していません。この下書きは、もうありません（別の画面で確定か破棄をしています）。今の処方は第2版です。')
    noDialog()
    expect(calls.filter(isFinalize)).toHaveLength(0)
    expectIn(closedCard(), '今の処方は第2版です。')
    expect(screenText()).not.toContain('処方は第1版のままです')
  })
})

describe('REQ-405 #1071 保存の失敗の見せ方（14.10。PR #1164 の画面の確認の U1）', () => {
  it('［下書きを保存する］が失敗したら、知らせにフォーカスが移り、カードにも失敗が残る。次に保存できたら、どちらも消える', async () => {
    const w = world({ rxs: [rx(p1, undefined, { draft: draft(2) })] })
    w.hooks.push({ when: isSave, reply: () => problem(500, 'x') })
    serve(w)
    show()
    await openRx()
    writeAndSave()
    await waitFor(() => expectIn(focused(), '保存できませんでした。時間をおいてもう一度試してください。'))
    expect(unsavedLine()?.textContent).toBe('保存できませんでした。この画面の入力は、まだ保存されていません。')
    expect(screenText()).not.toContain('保存しています…')
    fireEvent.click(within(panel()).getByRole('button', { name: '下書きを保存する' }))
    await waitFor(() => expect(screenText()).toContain('保存しました（'))
    expect(screenText()).not.toContain('保存できませんでした')
  })

  it.each([
    ['409 draft-revision-conflict', () => problem(409, 'draft-revision-conflict')],
    ['409 encounter-examination-finished', () => problem(409, 'encounter-examination-finished')],
    ['409 request-id-reused', () => problem(409, 'request-id-reused')],
    ['403 not-draft-author', () => problem(403, 'not-draft-author')],
    ['知らない符号の 409', () => problem(409, 'something-new')],
  ])('保存が %s で断られたら「保存しています…」を残さず、カードに保存できなかったことを出し、フォーカスは知らせに移る', async (_, reply) => {
    const w = world({ rxs: [rx(p1, undefined, { draft: draft(2) })] })
    w.hooks.push({ when: isSave, reply })
    serve(w)
    show()
    await openRx()
    writeAndSave()
    await waitFor(() => expect(focused().closest('[data-rx-notices]')).not.toBeNull())
    expect(screenText()).not.toContain('保存しています…')
    expect(unsavedLine()?.textContent).toContain('保存できませんでした')
  })

  it('400（行の誤り）は、面の上の知らせでなく、その行の誤りの文へフォーカスを移す', async () => {
    const w = world({ rxs: [rx(p1, undefined, { draft: draft(2) })] })
    w.hooks.push({ when: isSave, reply: () => json({ status: 400, errors: [{ lineNo: 1, field: 'dose.amount', code: 'not-a-number', allowedDecimals: null }] }, 400) })
    serve(w)
    show()
    await openRx()
    writeAndSave()
    await waitFor(() => expect(unsavedLine()?.textContent).toContain('保存できませんでした（入力の誤り 1 件）'))
    await waitFor(() => expectIn(focused(), '数字で入れてください'))
  })

  it('自動の保存が失敗しても、書いている欄からフォーカスを奪わず、カードに失敗を出す', async () => {
    const w = world({ rxs: [rx(p1, undefined, { draft: draft(2) })] })
    w.hooks.push({ when: isSave, reply: () => problem(500, 'x') })
    const calls = serve(w)
    show()
    await openRx()
    const box = correctionReasonBox(panel())
    box.focus()
    fireEvent.change(box, { target: { value: WRITTEN } })
    await waitFor(() => expect(calls.filter(isSave)).toHaveLength(1), { timeout: 5000 })
    await waitFor(() => expect(unsavedLine()).not.toBeNull())
    await settle()
    expect(focused()).toBe(correctionReasonBox(panel()))
    expect(correctionReasonBox(panel()).value).toBe(WRITTEN)
  }, 10000)
})

describe('REQ-405 #1071 確定の確かめ直しで、最初の確定が行われていないと決まる答え（14.10）', () => {
  it.each(['master-entry-unavailable', 'prescription-incomplete'])('409 %s：確かめ直しの窓に留めず、直す行があることを出す', async (code) => {
    const w = world({ rxs: [rx(p1, undefined, { draft: draft(2) })] })
    w.hooks.push({ when: isFinalize, reply: lost }, { when: isFinalize, reply: () => problem(409, code) })
    serve(w)
    show()
    await openRx()
    sendCorrection(await openCorrectionConfirm())
    fireEvent.click(await screen.findByRole('button', { name: '確定されたか確かめる' }))
    await seen('確定できない行があります。印の付いた行を直してください。')
    noDialog()
  })

  it('409 note-quantity-unacknowledged：窓を送る前に戻し、もう一度押すと確定できる', async () => {
    const w = world({ rxs: [rx(p1, undefined, { draft: draft(2) })] })
    w.hooks.push({ when: isFinalize, reply: lost }, { when: isFinalize, reply: () => problem(409, 'note-quantity-unacknowledged') })
    serve(w)
    show()
    await openRx()
    sendCorrection(await openCorrectionConfirm())
    fireEvent.click(await screen.findByRole('button', { name: '確定されたか確かめる' }))
    await seen('補足に量が書かれた行を確かめてください。')
    sendCorrection(screen.getByRole('dialog', { name: '処方の訂正を確定する' }))
    await seen('の訂正を確定しました')
  })
})

describe('REQ-405 #1071 状態を戻した受付に残る版1の下書き（14.18 の5）', () => {
  it.each(['accepted', 'pre_examined'] as const)('%s の受付では、版1の下書きの入力と確定は止まり、診察を始めずに破棄だけができる', async (status) => {
    const w = world({ rxs: [rx(p1, undefined, { versions: [], draft: draft(1) })] })
    w.visits[0].status = status
    const calls = serve(w)
    show()
    await openRx()
    expect(within(panel()).getAllByRole<HTMLInputElement>('textbox', { name: '量' }).every((b) => b.disabled || b.readOnly)).toBe(true)
    expect(disabled(within(panel()).getByRole('button', { name: '内容を確かめて確定する' }))).toBe(true)
    fireEvent.click(within(panel()).getByRole('button', { name: '下書きを破棄する' }))
    fireEvent.click(buttonIn(await screen.findByRole('dialog', { name: '処方の下書きを破棄する' }), '破棄する'))
    await waitFor(() => expect(calls.filter(isDiscard)).toHaveLength(1))
    expect(calls.find(isDiscard)?.body).toMatchObject({ patientId: 'p-1', encounterId: 'e-p-1', versionNumber: 1, attemptNumber: 1 })
    await waitFor(() => expectNotIn(panel(), drugX))
    expect(w.visits[0].status).toBe(status)
  })
})

describe('REQ-405 #1071 取消の受付（14.3 の表の最後の行）', () => {
  it('受付が取消なら、確定した処方のカードに［訂正する］［取消にする］を出さない（受付一覧の取消の行からは診察画面を開けないので、面だけで確かめる）', async () => {
    const w = world()
    serve(w)
    const one = (status: 'in_examination' | 'cancelled') =>
      render(
        <PrescriptionPanel
          encounterId="e-p-1" patient={{ ...p1, age: 68, sex: 'female' } as never} encounter={encounterJson({ ...w.visits[0], status }) as never} allergyText="" onRereadAllergy={() => undefined}
          onSummary={() => undefined} onDirtyChange={() => undefined} registerFlush={() => undefined}
        />,
      )
    one('in_examination')
    await screen.findByRole('button', { name: '訂正する' })
    cleanup()
    one('cancelled')
    const c = await waitFor(() => screen.getAllByRole('article')[0])
    expectIn(c, drugX)
    noButton(c, '訂正する')
    noButton(c, '取消にする')
  })
})

describe('REQ-323-5 #1071 記録・病名を取消した後の、残る処方の知らせ（14.13、HZ-140）', () => {
  it('記録の取消の後に残った処方を取消すと、残っている・受付を取り消せないという文と［処方の面を開く］が消え、受付の取消を頼む文に替わる', async () => {
    const w = world({ records: { 'e-p-1': [record(p1)] } })
    w.visits[0].status = 'examination_finished'
    serve(w)
    show()
    await openRx()
    fireEvent.click(buttonIn((await screen.findByRole('heading', { name: /記録1/ })).closest('article')!, '取消にする'))
    const d = await screen.findByRole('dialog', { name: '記録を取消にする' })
    fireEvent.change(within(d).getByLabelText(/取消の理由/), { target: { value: '架空の理由' } })
    fireEvent.click(buttonIn(d, '取消にする'))
    await seen('処方が残っていると、受付はまだ取り消せません。')
    // 記録の面の下で押した後に、すること（残る処方の取消）へ進めるよう、注意のボタンにフォーカスを置く
    await waitFor(() => expect(focused().textContent).toBe('処方の面を開く'))
    await cancelRx()
    await seen('を取消にしました')
    await waitFor(() => expect(screenText()).not.toContain('処方が残っていると、受付はまだ取り消せません'))
    expect(screenText()).not.toContain('は取消されていません')
    expect(screen.queryByRole('button', { name: '処方の面を開く' })).toBeNull()
    expect(screenText()).toContain('医事職員に受付の取消を頼んでください')
  })

  it('記録の取消の後に残る処方がなければ、フォーカスは［受付一覧に戻る］に置く', async () => {
    const w = world({ rxs: [], records: { 'e-p-1': [record(p1)] } })
    w.visits[0].status = 'examination_finished'
    serve(w)
    show()
    await openRx()
    fireEvent.click(buttonIn((await screen.findByRole('heading', { name: /記録1/ })).closest('article')!, '取消にする'))
    const d = await screen.findByRole('dialog', { name: '記録を取消にする' })
    fireEvent.change(within(d).getByLabelText(/取消の理由/), { target: { value: '架空の理由' } })
    fireEvent.click(buttonIn(d, '取消にする'))
    await seen('正しい患者への書き直しはまだです')
    await waitFor(() => expect(focused().textContent).toBe('受付一覧に戻る'))
    expect(screen.queryByRole('button', { name: '処方の面を開く' })).toBeNull()
  })

  it('病名を区分「取り違え」で取消した後、処方を読み直せなければ「残っていない」と読ませず、［処方の面を開く］を出す', async () => {
    const w = world({ diseases: { 'e-p-1': [disease(p1)] } })
    serve(w)
    show()
    await openRx()
    fireEvent.click(within(screen.getByRole('tablist', { name: '指示の面' })).getByRole('tab', { name: /^病名/ }))
    const row = (await screen.findByText('架空の脂質の病名', { selector: 'td *, td' })).closest('tr')!
    await waitFor(() => expect(disabled(buttonIn(row, '取消にする'))).toBe(false))
    fireEvent.click(buttonIn(row, '取消にする'))
    const d = await screen.findByRole('dialog')
    fireEvent.click(await within(d).findByRole('radio', { name: /^取り違え/ }))
    fireEvent.change(reasonBox(d), { target: { value: '架空の理由' } })
    for (const c of within(d).queryAllByRole<HTMLInputElement>('checkbox')) if (!c.checked) fireEvent.click(c)
    for (let i = 0; i < 3; i++) w.hooks.push({ when: isRxList(p1), reply: () => problem(500, 'x') })
    sendCancel(d)
    await waitFor(noDialog)
    await seen('この受付に処方が残っているか、確かめられませんでした。［処方の面を開く］で確かめてください。')
    expect(screen.getAllByRole('button', { name: '処方の面を開く' }).filter((b) => b.closest('footer') === null)).toHaveLength(1)
  })
})

describe('REQ-405 #1071 前の日の受付の診察画面（14.9）', () => {
  it('訂正の下書きの一覧から開いた前の日の受付を「本日」と書かず、一度着いた後に別の画面から戻ってもフォーカスを奪わない', async () => {
    const w = world({ rxs: [rx(p1, undefined, { draft: draft(2) })] })
    w.visits[0] = visit(p1, { serviceDate: YESTERDAY, status: 'examination_finished' })
    serve(w)
    show()
    fireEvent.click(await within(nav()).findByRole('button', { name: /処方の訂正の下書き/ }))
    fireEvent.click(await screen.findByRole('row', { name: /0000101/ }))
    fireEvent.click(screen.getByRole('button', { name: '診察画面を開く' }))
    await waitFor(() => expectIn(screen.getByRole('region', { name: /^診察/ }), '2026/12/22（本日ではありません） 09:55 受付'))
    await waitFor(() => expectIn(focused(), '訂正の下書き（第2版'))
    // 診察画面のどこにも、この受付を「本日」と書かない（次回の目安の見出し、参照の面の組とタブの名前を含む）
    const region = screen.getByRole('region', { name: /^診察/ })
    expectIn(region, '次回の目安（2026/12/22 09:55 の受付。本日ではありません）')
    expectIn(region, '受付日（2026/12/22。本日ではありません）')
    expect(within(region).getByRole('tab', { name: '受付日と前回' })).toBeTruthy()
    expect((region.textContent ?? '').replaceAll('本日ではありません', '')).not.toContain('本日')
    fireEvent.click(within(nav()).getByRole('button', { name: '基本情報' }))
    const exam = within(nav()).getByRole('button', { name: '診察' })
    exam.focus()
    fireEvent.click(exam)
    await waitFor(() => expectIn(panel(), '訂正の下書き（第2版'))
    await settle(0)
    expect(focused()).toBe(exam)
  })
})

describe('REQ-405 #1071 左の列の件数を読むとき（14.9）', () => {
  it('受付一覧を開いた・［一覧を読み直す］を押したときに読み、受付一覧の15秒ごとの自動の反映では読まない', async () => {
    vi.useRealTimers()
    vi.useFakeTimers({ toFake: ['Date', 'setInterval', 'clearInterval', 'setTimeout', 'clearTimeout'], shouldAdvanceTime: true })
    vi.setSystemTime(NOW)
    const w = world({ rxs: [rx(p1, undefined, { draft: draft(2), versions: [ver('rx-p-1', 1, { lines: [line(1, 'ZX0020', drugZ)] })] })] })
    const calls = serve(w)
    show()
    await openReception()
    const before = calls.filter(isOpenList).length
    for (let i = 0; i < 4; i++)
      await act(async () => {
        await vi.advanceTimersByTimeAsync(16_000)
      })
    expect(calls.filter((c) => c.path === '/api/encounters/refresh').length).toBeGreaterThan(1)
    expect(calls.filter(isOpenList)).toHaveLength(before)
    w.rxs[0].draft = null
    fireEvent.click(screen.getByRole('button', { name: '一覧を読み直す' }))
    await waitFor(() => expect(calls.filter(isOpenList)).toHaveLength(before + 1))
    await waitFor(() => expect(squeeze(nav().textContent)).toContain('処方の訂正の下書き（0件）'))
  })
})

describe('#1322 確定の窓を開かずに終わった知らせ（HZ-191。UI-6-2）', () => {
  it.each([
    ['版1の下書き（処方1）', '内容を確かめて確定する', 'rx-new'],
    ['訂正の下書き', '内容を確かめて訂正を確定する', 'rx-p-1'],
  ])('下書きが2つある：%sを押したら、知らせはその下書きのカードの中（押したボタンの行のすぐ上）だけに、そのボタンの名前で出る', async (_, name, id) => {
    const w = world({ rxs: [rx(p1, undefined, { draft: draft(2) }), rx(p1, 'rx-new', { versions: [], draft: draft(1) })] })
    serve(w)
    show()
    await openRx()
    const b = await within(panel()).findByRole('button', { name })
    await waitFor(() => expect(disabled(b)).toBe(false))
    fireEvent.click(b)
    fireEvent.click(screen.getByRole('tab', { name: /^次回の目安/ })) // 待つ間に別のタブへ移る
    await settle()
    noDialog()
    fireEvent.click(screen.getByRole('tab', { name: /^処方/ }))
    const notes = await within(panel()).findAllByText(/確定へ進んでいません。/)
    expect(notes.map((n) => squeeze(n.textContent))).toEqual([expect.stringContaining(`確定へ進んでいません。確定するときは、もう一度［${name}］を押してください。`)])
    expect(notes[0].closest('[data-rx-card]')?.getAttribute('data-rx-card')).toBe(id)
    expect(notes[0].closest('[tabindex]')!.nextElementSibling!.contains(within(panel()).getByRole('button', { name }))).toBe(true)
  })
})
