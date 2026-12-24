// #1071：処方の訂正・取消の画面の、受入テスト（*.issue1071.test.tsx）にない振る舞いの試験（docs/specs/prescriptions-ui.md 14.18 の「実装で決めたこと」）。
// 架空の患者・職員・薬だけを使う。偽のサーバーと操作は、受入テストの部品（correctionKit.test.tsx）を使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import {
  buttonIn, cancelRx, correctionReasonBox, disabled, disease, draft, drugX, encounterJson, expectIn, expectNotIn, focused, isDiscard, isOpenList, isRxList, isSave, line, drugZ, nav, noButton, noDialog, NOW, openCorrectionConfirm, openReception, openRx,
  p1, panel, problem, record, rx, screenText, seen, sendCancel, sendCorrection, serve, settle, show, squeeze, reasonBox, ver, visit, world, YESTERDAY,
} from './correctionKit.test'
import { PrescriptionPanel } from './PrescriptionPanel'

configure({ asyncUtilTimeout: 3000 })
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
    await cancelRx()
    await seen('を取消にしました')
    await waitFor(() => expect(screenText()).not.toContain('処方が残っていると、受付はまだ取り消せません'))
    expect(screenText()).not.toContain('は取消されていません')
    expect(screen.queryByRole('button', { name: '処方の面を開く' })).toBeNull()
    expect(screenText()).toContain('医事職員に受付の取消を頼んでください')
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
