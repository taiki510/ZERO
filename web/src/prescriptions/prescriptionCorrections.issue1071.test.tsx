// #1071（リスクA）実装前の受入テスト：確定した処方の訂正（docs/specs/prescriptions-ui.md 14.3〜14.5・14.7・14.8・14.10・14.12）。
// 実装がまだないので、今は落ちる（落ちる理由は、ボタン・窓・印がまだないこと）。
// 設計にないため決めた読み方：
//   (a) 確定・取消・訂正の下書きのカードは、今と同じ article。訂正の下書きの「訂正の理由」は名前つきの欄（見本 pc-draft.html）。
//   (b) 番号の名前は versionNumber・attemptNumber（prescriptions.md 15.7 の破棄の本文と同じ）。
//   (c) R4（確定の確かめ直しが 409 prescription-cancelled）の文は、「確定していません」と言い切らないことと、取消になっていることだけを照らす。
// 架空の患者・職員・薬だけを使う。
import { cleanup, configure, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import {
  buttonIn, cancellation, cancelRx, card, correctionReasonBox, disabled, doctor2, draft, drugX, drugY, drugZ, expectIn, expectNotIn, focused, focusOn, hold, isCancel, isDiscard, isEncounter, isFinalize, isRxList, isSave, isSlips, isSources, isStart,
  isVersions, line, lost, noButton, noDialog, NOW, openCorrectionConfirm, openExam, openRx, p1, p1b, panel, problem, reason500, rx, rxTab, screenText, seen, sendCorrection, serve, settle, show, squeeze, startCorrection, textOf, ver, world,
  type Call, type Rx, type Status, type World,
} from './correctionKit.test'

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

const ctx = { patientId: 'p-1', encounterId: 'e-p-1' }
const setReason = (el: HTMLElement, value: string) => fireEvent.change(correctionReasonBox(el), { target: { value } })
const amounts = (el: HTMLElement) => within(el).getAllByRole<HTMLInputElement>('textbox', { name: '量' })
const setAmount = (el: HTMLElement, i: number, value: string) => {
  fireEvent.change(amounts(el)[i], { target: { value } })
  fireEvent.blur(amounts(el)[i])
}
/** 訂正の下書き（既に理由まで書けていて、そのまま確定できる）のある受付。 */
const withDraft = (over: Parameters<typeof draft>[1] = {}, rxOver: Partial<Rx> = {}): World => world({ rxs: [rx(p1, undefined, { draft: draft(2, over), ...rxOver })] })
/** 変更の表の行（見出しの行を除く）を、所・元・新しい版の文字で返す。 */
function changes(d: HTMLElement) {
  const table = within(d).getAllByRole('table').find((t) => textOf(t).includes('第1版（元）'))!
  return within(table).getAllByRole('row').slice(1).map((r) => [...r.children].map((c) => squeeze(c.textContent)))
}

describe('REQ-405 #1071 訂正を始める（14.4、PU-8・PU-10）', () => {
  it('［訂正する］は、開いた患者・受付と押したカードの版を送り、同じ位置で訂正の下書きに替わり、フォーカスは「訂正の理由」の欄に置き、今の処方は第1版のままと出る', async () => {
    const w = world({ rxs: [rx(p1, 'rx-a'), rx(p1, 'rx-b', { versions: [ver('rx-b', 1, { lines: [line(1, 'ZX0020', drugZ)] })] })] })
    const calls = serve(w)
    show()
    await openRx()
    const c = await startCorrection(drugZ)
    expect(calls.filter(isStart)).toHaveLength(1)
    expect(calls.find(isStart)!.path).toBe('/api/prescriptions/rx-b/corrections')
    expect(calls.find(isStart)!.body).toMatchObject({ ...ctx, baseVersionId: 'rx-b-v1' })
    expect(typeof calls.find(isStart)!.body.requestId).toBe('string')
    await waitFor(() => expect(focused()).toBe(correctionReasonBox(c)))
    expectIn(c, '訂正の下書き（第2版。元：第1版）')
    expectIn(c, '今の処方は第1版のままです')
    expectIn(c, '訂正の理由が空です')
    // もう1件の処方は確定のまま
    expectIn(await card(drugX), '確定（第1版。確定：架空 一郎')
    noDialog()
  })

  it('訂正の下書きの行の違いを元の版の値で示し、足した行・消した行・院外と院内の違いを言葉で出す。増減の判定は出さない', async () => {
    const lines = [line(1, 'ZX0001', drugX, '2'), line(2, 'ZX0020', drugZ)]
    serve(withDraft({ lines, dispensing: 'inside' }))
    show()
    await openRx()
    const c = (await within(panel()).findByRole('textbox', { name: /訂正の理由/ })).closest('article')!
    await waitFor(() => expectIn(c, '変更あり　第1版：1回量 1錠（製剤量）'))
    expectIn(c, '足した行')
    expect(textOf(c)).toMatch(new RegExp(`消した行：.*${squeeze(drugY)}`))
    expectIn(c, '変更あり　第1版：院外処方')
    for (const word of ['増えました', '減りました', '増量', '減量']) expectNotIn(c, word)
    // 変えていない行（薬は同じで量だけ違う1行目以外）に「変更あり」を増やさない：行の違い1つと、院外・院内の1つ
    expect(textOf(c).split('変更あり').length - 1).toBe(2)
  })

  it('PC-V11（訂正の作成だけ）：届かなかったとき「始められたか確かめられませんでした」と出し、もう一度押すと同じ requestId・同じ本文を送って、下書きは1つだけ。二度押しでも要求は1つ', async () => {
    const w = world()
    w.hooks.push({ when: isStart, reply: lost })
    const calls = serve(w)
    show()
    await openRx()
    const b = buttonIn(await card(), '訂正する')
    fireEvent.click(b)
    fireEvent.click(b)
    await seen('訂正を始められたか確かめられませんでした。［訂正する］をもう一度押してください（二重にはなりません）。')
    expect(screenText()).not.toContain('訂正を始めていません')
    expect(screenText()).not.toContain('処方は変わっていません')
    expect(calls.filter(isStart)).toHaveLength(1)
    await startCorrection()
    const sent = calls.filter(isStart)
    expect(sent).toHaveLength(2)
    expect(sent[1].body).toEqual(sent[0].body)
    expect(w.rxs[0].attempts).toBe(1)
  })

  it('PC-V11（訂正の作成だけ）：サーバーには届いて応答だけが失われたときは、一覧を読み直して始まっていた下書きを開き、2つ目の下書きを作らない', async () => {
    const w = world()
    w.hooks.push({ when: isStart, reply: (go) => { go(); return lost() } })
    const calls = serve(w)
    show()
    await openRx()
    const c = await startCorrection()
    expectIn(c, '訂正の下書き（第2版。元：第1版）')
    expect(screenText()).not.toContain('訂正を始められませんでした')
    expect(calls.filter(isStart)).toHaveLength(1)
    expect(w.rxs[0].attempts).toBe(1)
  })

  const refused: [string, (w: World) => void, string[], string[]][] = [
    ['version-not-latest', (w) => void w.rxs[0].versions.push(ver('rx-p-1', 2)), ['訂正を始めていません。この処方は、別の画面で訂正されて第2版になっています。一覧を読み直しました。'], []],
    ['open-draft-exists', (w) => void (w.rxs[0].draft = draft(2)), ['訂正の下書きが既にあります。続きから書けます。'], []],
    ['prescription-cancelled', (w) => void (w.rxs[0].cancellation = cancellation()), ['訂正を始めていません。この処方は、既に取消になっています。一覧を読み直しました。'], []],
    ['encounter-cancelled', (w) => void (w.visits[0].status = 'cancelled'), ['訂正を始めていません。', 'この受付は取り消されています。受付一覧を読み直してください。'], []],
    ['prescription-context-mismatch', (w) => void w.hooks.push({ when: isStart, reply: () => problem(409, 'prescription-context-mismatch') }), ['訂正を始めていません。', 'この画面は、開いている患者・受付と合いません。', '受付一覧から開き直してください。'], []],
    ['not-prescription-author（403）', (w) => void w.hooks.push({ when: isStart, reply: () => problem(403, 'not-prescription-author') }), ['この処方を確定した医師だけが、訂正・取消をできます。'], ['権限がありません']],
    ['500', (w) => void w.hooks.push({ when: isStart, reply: () => problem(500, 'x') }), ['訂正を始められませんでした。処方は変わっていません。もう一度押してください。'], []],
  ]
  it.each(refused)('PC-V10（訂正の作成の %s だけ）：始めていないことを先に書いた文が出て、下書きを始めたように見せない', async (_, change, texts, never) => {
    const w = world()
    const calls = serve(w)
    show()
    await openRx()
    const b = buttonIn(await card(), '訂正する')
    change(w)
    fireEvent.click(b)
    await waitFor(() => expect(calls.filter(isStart)).toHaveLength(1))
    for (const t of texts) await seen(t)
    for (const t of never) expect(screenText()).not.toContain(squeeze(t))
    noDialog()
    if (_ !== 'open-draft-exists') expect(within(panel()).queryByRole('textbox', { name: /訂正の理由/ })).toBeNull()
    else await within(panel()).findByRole('textbox', { name: /訂正の理由/ })
  })

  it('HZ-007（訂正の作成の応答が遅れた場合だけ）：P1 の訂正を始めて P1\' の診察画面を開いた後に応答が届いても、P1\' の画面に訂正の下書きも P1 の薬の名前も出ない', async () => {
    const w = world({ rxs: [rx(p1), rx(p1b, undefined, { versions: [ver('rx-p-2', 1, { lines: [line(1, 'ZX0020', drugZ)] })] })] })
    const h = hold(isStart)
    w.hooks.push(h)
    const calls = serve(w)
    show()
    await openRx()
    fireEvent.click(buttonIn(await card(), '訂正する'))
    await waitFor(() => expect(calls.filter(isStart)).toHaveLength(1))
    await openRx(p1b)
    h.release()
    await settle()
    expect(textOf(panel())).not.toContain(squeeze(drugX))
    expect(within(panel()).queryByRole('textbox', { name: /訂正の理由/ })).toBeNull()
    expectIn(await card(drugZ), '確定（第1版。')
  })
})

describe('REQ-405 #1071 保存・確定・破棄は、見ている下書きの版と試みの番号を送る（PU-8、#1077 の E1）', () => {
  it('保存・確定・破棄の本文に、開いた患者・受付と、押したカードの versionNumber・attemptNumber・revision が入る', async () => {
    const w = withDraft({ attemptNumber: 3, revision: 7 })
    const calls = serve(w)
    show()
    await openRx()
    const c = (await within(panel()).findByRole('textbox', { name: /訂正の理由/ })).closest('article')!
    setAmount(c, 0, '2')
    await waitFor(() => expect(disabled(buttonIn(c, '下書きを保存する'))).toBe(false))
    fireEvent.click(buttonIn(c, '下書きを保存する'))
    await waitFor(() => expect(calls.filter(isSave).length).toBeGreaterThan(0))
    expect(calls.filter(isSave)[0].body).toMatchObject({ ...ctx, versionNumber: 2, attemptNumber: 3, expectedRevision: 7, correctionReason: reason500, dispensing: 'outside' })
    const d = await openCorrectionConfirm()
    sendCorrection(d)
    await waitFor(() => expect(calls.filter(isFinalize)).toHaveLength(1))
    expect(calls.filter(isFinalize)[0].body).toMatchObject({ ...ctx, versionNumber: 2, attemptNumber: 3 })
    await waitFor(() => expect(w.rxs[0].versions).toHaveLength(2))
    // 確定した中身は、窓に出した量
    expect((w.rxs[0].versions[1].lines[0].dose as { amount: string }).amount).toBe('2')
  })

  it('同じ処方の下書きが別のタブで破棄され、作り直されて番号が替わっていたら、前の番号のまま送って断られ、確定したと出ない（窓の中身と違う下書きを確定しない）', async () => {
    const w = withDraft()
    const calls = serve(w)
    show()
    await openRx()
    const d = await openCorrectionConfirm()
    w.rxs[0].draft = draft(2, { attemptNumber: 2, revision: 2, lines: [line(1, 'ZX0020', drugZ)] })
    sendCorrection(d)
    await waitFor(() => expect(calls.filter(isFinalize)).toHaveLength(1))
    expect(calls.filter(isFinalize)[0].body).toMatchObject({ versionNumber: 2, attemptNumber: 1 })
    await settle()
    expect(w.rxs[0].versions).toHaveLength(1)
    expect(screenText()).not.toContain('訂正を確定しました')
  })

  it('破棄は、戻せないことと今の処方が第1版のままであることを示した窓を通り、［やめる］では送らず、［破棄する］で押したカードの番号を送り、知らせにフォーカスが移る', async () => {
    const w = withDraft({ attemptNumber: 2 })
    const calls = serve(w)
    show()
    await openRx()
    const open = async () => {
      fireEvent.click(await within(panel()).findByRole('button', { name: '訂正の下書きを破棄する' }))
      return screen.findByRole('dialog', { name: '訂正の下書きを破棄する' })
    }
    const first = await open()
    expectIn(first, '訂正の下書き（第2版）を破棄します。入れた内容と理由は戻せません。今の処方は第1版のままです。')
    fireEvent.click(buttonIn(first, 'やめる'))
    await waitFor(noDialog)
    expect(calls.filter(isDiscard)).toHaveLength(0)
    fireEvent.click(buttonIn(await open(), '破棄する'))
    await waitFor(() => expect(calls.filter(isDiscard)).toHaveLength(1))
    expect(calls.find(isDiscard)!.body).toMatchObject({ ...ctx, versionNumber: 2, attemptNumber: 2 })
    await seen('訂正の下書きを破棄しました（10:45）。処方は第1版のままです。')
    await focusOn('訂正の下書きを破棄しました')
    expectIn(await card(), '確定（第1版。')
  })
})

describe('REQ-405 #1071 訂正の確定の窓（14.5。PC-V2b、HZ-560）', () => {
  const same = '院外・院内も、薬の行も、第1版と同じです。'
  const oneChanged = () => [line(1, 'ZX0001', drugX, '2'), line(2, 'ZX0014', drugY)]
  const insideFirst = { versions: [ver('rx-p-1', 1, { dispensing: 'inside' })] }

  it.each<[string, Parameters<typeof draft>[1], Partial<Rx>, string, string, string[][]]>([
    ['(1) 院外から院内へだけ変えた', { dispensing: 'inside' }, {}, '院外処方　第1版 → 院内処方　第2版', '第1版からの変更（院外・院内だけ。薬の行は第1版と同じです）', [['院外・院内変更あり', '院外処方', '院内処方']]],
    ['(2) 院内から院外へだけ変えた', { dispensing: 'outside' }, insideFirst, '院内処方　第1版 → 院外処方　第2版', '第1版からの変更（院外・院内だけ。薬の行は第1版と同じです）', [['院外・院内変更あり', '院内処方', '院外処方']]],
    ['(3) 院外・院内と薬1行を変えた', { dispensing: 'inside', lines: oneChanged() }, {}, '院外処方　第1版 → 院内処方　第2版', '第1版からの変更（院外・院内と、薬 1行）', [['院外・院内変更あり', '院外処方', '院内処方'], [drugX, '1回量1錠', '1回量2錠']]],
  ])('PC-V2b %s：版の文に前と後の院外・院内が出て、変更の表の先頭の行がその違いになり、「同じです」とは出ない', async (_, over, rxOver, versions, title, rows) => {
    serve(withDraft(over, rxOver))
    show()
    await openRx()
    const d = await openCorrectionConfirm()
    expectIn(d, `${versions}（第1版は「訂正済み」として残り、書き換えられません）。受付の状態は変わりません。`)
    expectIn(d, title)
    expectNotIn(d, same)
    const shown = changes(d)
    expect(shown).toHaveLength(rows.length)
    expect(shown[0]).toEqual(rows[0])
    rows.slice(1).forEach((r, i) => r.forEach((t) => expect(shown[i + 1].join('｜')).toContain(squeeze(t))))
    expectIn(d, '第2版の全体（確定する内容）')
    expectIn(d, reason500)
  })

  it('PC-V2b (4) 理由だけを書いた：「院外・院内も、薬の行も、第1版と同じです。」と出て、変更の表は出ない。版の文には前と後の院外・院内が出る', async () => {
    serve(withDraft())
    show()
    await openRx()
    const d = await openCorrectionConfirm()
    expectIn(d, '院外処方　第1版 → 院外処方　第2版')
    expectIn(d, same)
    expect(within(d).queryAllByRole('table').filter((t) => textOf(t).includes('第1版（元）'))).toHaveLength(0)
  })

  it('足した行と消した行は、もう一方の列が「（なし）」になり、数が見出しに入る', async () => {
    serve(withDraft({ lines: [line(1, 'ZX0001', drugX), line(2, 'ZX0020', drugZ)] }))
    show()
    await openRx()
    const d = await openCorrectionConfirm()
    expectIn(d, '第1版からの変更（薬 2行）')
    const shown = changes(d).map((r) => r.join('｜'))
    const added = shown.filter((r) => r.includes(squeeze(drugZ)))
    const removed = shown.filter((r) => r.includes(squeeze(drugY)))
    expect(added).toHaveLength(1)
    expect(removed).toHaveLength(1)
    expect(changes(d).find((r) => r.join('｜') === added[0])![1]).toContain('（なし）')
    expect(changes(d).find((r) => r.join('｜') === removed[0])![2]).toContain('（なし）')
    expect(shown.some((r) => r.includes(squeeze(drugX)))).toBe(false)
  })

  it('PC-V1・PC-V2 の項目のうち窓にあることだけ（画面の中に見えるかは通し試験）：患者の氏名・患者ID・生年月日と年齢、操作している受付と状態、「本日」が窓に出る。前の日の受付には「（本日）」が付かない', async () => {
    const w = withDraft()
    w.visits[0].status = 'examination_finished'
    serve(w)
    show()
    await openRx()
    const d = await openCorrectionConfirm()
    for (const t of ['架空 春子', '0000101', '1958/03/14', '満68歳', '操作している受付：2026/12/23 09:55 受付（本日）', '診察終了']) expectIn(d, t)
    cleanup()
    vi.setSystemTime(new Date('2026-12-24T01:45:00Z')) // 翌日。受付は前の日になる
    show()
    await openRx()
    const next = await openCorrectionConfirm()
    expectIn(next, '操作している受付：2026/12/23')
    expectNotIn(next, '（本日）')
  })

  it('確定できると、処方を中身で名指しした完了にフォーカスが移り、第1版は消えずに版の一覧で読める', async () => {
    const w = withDraft({ dispensing: 'inside' })
    serve(w)
    show()
    await openRx()
    sendCorrection(await openCorrectionConfirm())
    await seen(`処方（${drugX} ほか1剤）の訂正を確定しました（10:45）。第1版は［古い版を見る］で読めます。`)
    await waitFor(noDialog)
    await focusOn('の訂正を確定しました')
    expect(w.rxs[0].versions.map((v) => v.dispensing)).toEqual(['outside', 'inside'])
    const c = await card()
    expectIn(c, '訂正あり（第2版。確定：架空 一郎')
    expectIn(c, `訂正の理由：${reason500}`)
    fireEvent.click(buttonIn(c, '古い版を見る'))
    await waitFor(async () => expectIn(await card(), '訂正済み（第2版に置き換え）'))
  })

  it('PC-V11（訂正の確定だけ）：応答が届かない後の［確定されたか確かめる］は同じ requestId・同じ本文を送り、確定は1回だけ。二度押しでも要求は1つ', async () => {
    const w = withDraft()
    w.hooks.push({ when: isFinalize, reply: (go) => { go(); return lost() } })
    const calls = serve(w)
    show()
    await openRx()
    const d = await openCorrectionConfirm()
    const b = buttonIn(d, '訂正を確定する')
    fireEvent.click(b)
    fireEvent.click(b)
    fireEvent.click(await screen.findByRole('button', { name: '確定されたか確かめる' }))
    await seen('の訂正を確定しました')
    const sent = calls.filter(isFinalize)
    expect(sent).toHaveLength(2)
    expect(sent[1].body).toEqual(sent[0].body)
    expect(w.rxs[0].versions).toHaveLength(2)
  })

  it('#1077 の R4・PC-V10（確定の prescription-cancelled だけ）：最初の送信で断られたら「確定していません」、結果が分からない後の確かめ直しで断られたら「確定していません」と言い切らない', async () => {
    const first = withDraft()
    serve(first)
    show()
    await openRx()
    const d = await openCorrectionConfirm()
    first.rxs[0].draft = null
    first.rxs[0].cancellation = cancellation()
    sendCorrection(d)
    await seen('確定していません。この処方は、既に取消になっています。')
    cleanup()

    // 訂正は届いて確定し、その後に別のタブで取消された。確かめ直しは 409（確定そのものは行われていた）
    const second = withDraft()
    second.hooks.push({ when: isFinalize, reply: (go) => { go(); return lost() } })
    second.hooks.push({ when: isFinalize, reply: () => problem(409, 'prescription-cancelled') })
    const calls = serve(second)
    show()
    await openRx()
    sendCorrection(await openCorrectionConfirm())
    const again = await screen.findByRole('button', { name: '確定されたか確かめる' })
    second.rxs[0].cancellation = cancellation({ cancelledVersionNumber: 2 })
    fireEvent.click(again)
    await waitFor(() => expect(calls.filter(isFinalize)).toHaveLength(2))
    await seen('既に取消になっています')
    await settle()
    expect(screenText()).not.toContain('確定していません')
    expect(screenText()).not.toContain('処方は変わっていません')
  })

  it.each(['correction-reason-required', 'correction-reason-too-long'])('PC-V10（400 %s だけ）：「訂正の理由を入れてください（1〜500文字）」と出し、入力を残す', async (code) => {
    const w = withDraft()
    w.hooks.push({ when: isFinalize, reply: () => problem(400, code) })
    serve(w)
    show()
    await openRx()
    sendCorrection(await openCorrectionConfirm())
    await seen('訂正の理由を入れてください（1〜500文字）')
    expect(correctionReasonBox(panel()).value).toBe(reason500)
    expect(w.rxs[0].versions).toHaveLength(1)
  })
})

describe('REQ-405 #1071 カードの出し方と操作の条件（14.3）', () => {
  it('PC-V3b：別の医師が確定した処方には［訂正する］［取消にする］が出ず、確定した医師の名前で誰に頼むかが出る（氏名でなく職員の ID で見分ける）', async () => {
    // 氏名が同じ別の医師：氏名で比べていると、書き手と読んでボタンを出す
    const namesake = { staffId: 'd-9', displayName: '架空 一郎' }
    serve(world({ rxs: [rx(p1, 'rx-a', { author: doctor2 }), rx(p1, 'rx-b', { author: namesake, versions: [ver('rx-b', 1, { finalizedBy: namesake, lines: [line(1, 'ZX0020', drugZ)] })] })] }))
    show()
    await openRx()
    const c = await card()
    await waitFor(() => expectIn(c, '訂正・取消は、確定した医師（架空 二郎）だけができます。'))
    noButton(c, '訂正する')
    noButton(c, '取消にする')
    const other = await card(drugZ)
    expectIn(other, '訂正・取消は、確定した医師（架空 一郎）だけができます。')
    noButton(other, '訂正する')
    noButton(other, '取消にする')
  })

  it('PC-V3b：応答に viewerStaffId がないときは決めつけずボタンを出し、403 で「この処方を確定した医師だけが、訂正・取消をできます。」と出す', async () => {
    const w = world({ viewer: false, rxs: [rx(p1, undefined, { author: doctor2 })] })
    const calls = serve(w)
    show()
    await openRx()
    expectNotIn(await card(), 'だけができます')
    fireEvent.click(buttonIn(await card(), '訂正する'))
    await seen('この処方を確定した医師だけが、訂正・取消をできます。')
    expect(calls.filter(isStart)).toHaveLength(1)
    await cancelRx()
    await waitFor(() => expect(calls.filter(isCancel)).toHaveLength(1))
    await waitFor(noDialog)
    await seen('この処方を確定した医師だけが、訂正・取消をできます。')
    expectNotIn(document.body, 'を取消にしました')
    expect(w.rxs[0].cancellation).toBeNull()
  })

  it('HZ-141（カードの印だけ）：別の医師が訂正中の処方に「訂正中」と、誰が書いていて上が訂正する前の内容であることが出て、操作は出ない', async () => {
    serve(world({ rxs: [rx(p1, undefined, { author: doctor2, draft: draft(2) })] }))
    show()
    await openRx()
    const c = await card()
    await waitFor(() => expectIn(c, '架空 二郎 医師が第2版を書いています。上は訂正する前の内容です。'))
    expectIn(c, '訂正中')
    noButton(c, '訂正する')
    noButton(c, '取消にする')
  })

  it.each<Status>(['accepted', 'pre_examined'])('PC-V3c（カードだけ。HZ-158）：%s に戻した受付では、［訂正する］は押せず理由が出て、［取消にする］は診察を始めずに押せて取消まででき、受付の状態は変わらない', async (status) => {
    const w = world()
    w.visits[0].status = status
    const calls = serve(w)
    show()
    await openRx()
    const c = await card()
    expect(disabled(buttonIn(c, '訂正する'))).toBe(true)
    expectIn(c, '訂正は、［診察を始める］を押してから書けます。')
    await cancelRx()
    await seen('を取消にしました')
    expect(calls.filter((x) => x.path.endsWith('/start-examination'))).toHaveLength(0)
    expect(w.visits[0].status).toBe(status)
    expect(w.rxs[0].cancellation).not.toBeNull()
  })

  it.each<Status>(['accepted', 'pre_examined'])('PC-V3c（訂正の下書きがある場合だけ）：%s に戻した受付では、下書きの入力と確定は止まり、［取消にする］は出ず、破棄はできて、その後に取消にできる', async (status) => {
    const w = withDraft()
    w.visits[0].status = status
    const calls = serve(w)
    show()
    await openRx()
    const c = await card()
    await waitFor(() => expectIn(c, '訂正の下書き（第2版。元：第1版）'))
    const reason = correctionReasonBox(c)
    expect(reason.readOnly || reason.disabled).toBe(true)
    for (const a of amounts(c)) expect(a.readOnly || a.disabled).toBe(true)
    const confirm = within(c).queryByRole('button', { name: '内容を確かめて訂正を確定する' })
    if (confirm !== null) expect(disabled(confirm)).toBe(true)
    noButton(c, '取消にする')
    fireEvent.click(buttonIn(c, '訂正の下書きを破棄する'))
    fireEvent.click(buttonIn(await screen.findByRole('dialog', { name: '訂正の下書きを破棄する' }), '破棄する'))
    await waitFor(() => expect(calls.filter(isDiscard)).toHaveLength(1))
    await waitFor(async () => expect(disabled(buttonIn(await card(), '取消にする'))).toBe(false))
    expect(calls.filter(isSave)).toHaveLength(0)
  })

  it.each<Status>(['examination_finished', 'awaiting_billing', 'settled'])('%s の受付でも、訂正の下書きは書けて確定できる（版1の下書きの「診察終了以後は読むだけ」を当てない）', async (status) => {
    const w = world()
    w.visits[0].status = status
    const calls = serve(w)
    show()
    await openRx()
    const c = await startCorrection()
    setReason(c, reason500)
    setAmount(c, 0, '2')
    sendCorrection(await openCorrectionConfirm())
    await seen('の訂正を確定しました')
    expect(calls.filter(isFinalize)).toHaveLength(1)
    expect(w.rxs[0].versions[1]).toMatchObject({ versionNumber: 2, correctionReason: reason500 })
    expect(w.visits[0].status).toBe(status)
  })

  it('取消の受付では、［訂正する］［取消にする］を出さない', async () => {
    const w = world()
    serve(w)
    show()
    await openRx()
    // 取消の前は、どちらも出る
    await within(await card()).findByRole('button', { name: '訂正する' })
    buttonIn(await card(), '取消にする')
    cleanup()
    // 受付一覧の取消の行には［診察画面を開く］が出ない。取消の受付の診察画面が開くのは、一覧を読んだ後に別の端末で取り消されたとき。
    // 一覧は「診察中」のまま、診察画面が受付を読む時点で取消になっている形にする
    w.hooks.push({
      when: isEncounter(p1),
      reply: (go) => {
        w.visits[0].status = 'cancelled'
        return go()
      },
    })
    show()
    await openRx()
    expect(w.hooks).toHaveLength(0)
    await seen('この受付は取り消されています。受付一覧を読み直してください。')
    const c = await card()
    expectIn(c, '確定（第1版。確定：架空 一郎')
    noButton(c, '訂正する')
    noButton(c, '取消にする')
  })

  it('#1077 の R1：確定したカードは、サーバーの並び（版1を確定した順）のまま並び、訂正しても順と番号が変わらない', async () => {
    const w = world({
      rxs: [
        rx(p1, 'rx-a', { versions: [ver('rx-a', 1), ver('rx-a', 2, { finalizedAt: '2026-12-23T01:40:00Z' })] }), // 後から訂正した1件目
        rx(p1, 'rx-b', { versions: [ver('rx-b', 1, { lines: [line(1, 'ZX0020', drugZ)] })] }),
      ],
    })
    serve(w)
    show()
    await openRx()
    const names = () => within(panel()).getAllByRole('article').map((a) => (/処方\d+/.exec(textOf(a) + (a.getAttribute('aria-label') ?? '')) ?? [''])[0] + (textOf(a).includes(squeeze(drugX)) ? 'X' : 'Z'))
    await card(drugZ)
    expectIn(await card(drugX), '訂正あり（第2版。')
    expect(names()).toEqual(['処方1X', '処方2Z'])
  })
})

describe('REQ-405 #1071 タブの数（14.3。PC-V7）', () => {
  const tab = () => squeeze(rxTab().getAttribute('aria-label') ?? rxTab().textContent)

  it('PC-V7：自分の訂正の下書きは「下書き」に数えず「訂正中」に数え、「記録を確定できません」の数にも入れない。版1の下書きは数える', async () => {
    const w = withDraft()
    serve(w)
    show()
    await openRx()
    await waitFor(() => expect(tab()).toContain('訂正中1'))
    expect(tab()).toContain('下書き0')
    expect(tab()).toContain('確定1')
    expect(tab()).not.toContain('取消')
    expect(screenText()).not.toMatch(/記録を確定できません/)
    expect(screenText()).toContain(squeeze('処方の訂正中：1件（この確定には入りません）'))
    cleanup()
    w.rxs.push(rx(p1, 'rx-new', { versions: [], draft: draft(1, { lines: [line(1, 'ZX0020', drugZ)] }) }))
    show()
    await openRx()
    await waitFor(() => expect(tab()).toContain('訂正中1'))
    expect(tab()).toContain('下書き1')
  })

  it('PC-V7：別の医師の訂正の下書きも「下書き」と「記録を確定できません」の数に入れず、取消した処方は「取消」に数える', async () => {
    const w = world({ rxs: [rx(p1, undefined, { author: doctor2, draft: draft(2) }), rx(p1, 'rx-c', { versions: [ver('rx-c', 1, { lines: [line(1, 'ZX0020', drugZ)] })], cancellation: cancellation() })] })
    serve(w)
    show()
    await openRx()
    await waitFor(() => expect(tab()).toContain('訂正中1'))
    expect(tab()).toContain('下書き0')
    expect(tab()).toContain('取消1')
    expect(screenText()).not.toMatch(/記録を確定できません/)
  })
})

describe('REQ-405 #1071 取消した処方と版の一覧（14.8。PC-V6、HZ-136）', () => {
  it('PC-V6：第2版で取消した処方は見出しだけが出て、薬の行は開くまで出ず、開いた中身の上に今の処方でないことが出る。写す・印刷・訂正・取消の操作はない', async () => {
    const cancelled = rx(p1, undefined, { versions: [ver('rx-p-1', 1), ver('rx-p-1', 2)], cancellation: cancellation({ cancelledVersionNumber: 2 }) })
    serve(world({ rxs: [cancelled] }))
    show()
    await openRx()
    const c = await card()
    for (const t of ['取消（架空 一郎', '10:44', '第2版のときに取消', '区分：取り違え', `${drugX} ほか1剤`, '架空の理由：同じ読みの別の患者に確定した']) expectIn(c, t)
    expectNotIn(c, '1日2回 朝夕食後')
    expectNotIn(c, drugY)
    for (const name of ['訂正する', '取消にする', '処方箋を印刷する', /写す/]) noButton(c, name)
    await seen('今の処方はありません（取消した処方が 1件あります）。')
    fireEvent.click(buttonIn(c, '取消した内容を開く'))
    await waitFor(() => expectIn(c, '取消した処方の中身です。今の処方ではありません。'))
    expectIn(c, drugY)
    fireEvent.click(buttonIn(c, '古い版を見る'))
    await waitFor(() => expectIn(c, '訂正済み（第2版に置き換え）'))
    expect(textOf(c).replaceAll(squeeze('今の処方ではありません'), '')).not.toContain('今の処方')
  })

  it('PC-V6：第3版まである処方の版の一覧は新しい順で、状態の文字が表のとおり。古い版の中身の上に「第1版（古い版）の中身です。今の処方ではありません。」が出る', async () => {
    const third = rx(p1, undefined, { versions: [ver('rx-p-1', 1, { lines: [line(1, 'ZX0001', drugX, '7')] }), ver('rx-p-1', 2), ver('rx-p-1', 3)] })
    const w = world({ rxs: [third] })
    const h = hold(isVersions)
    w.hooks.push(h)
    const calls = serve(w)
    show()
    await openRx()
    const c = await card()
    fireEvent.click(buttonIn(c, '古い版を見る'))
    await waitFor(() => expectIn(c, '版を読み込んでいます…'))
    h.release()
    await waitFor(() => expectIn(c, '訂正済み（第3版に置き換え）'))
    expectIn(c, '訂正済み（第2版に置き換え）')
    const opens = within(c).getAllByRole('button', { name: /中身を開く/ })
    expect(opens.length).toBeGreaterThanOrEqual(2)
    // 新しい順：最後の行が第1版
    const t = textOf(c)
    expect(t.lastIndexOf(squeeze('訂正済み（第2版に置き換え）'))).toBeGreaterThan(t.lastIndexOf(squeeze('訂正済み（第3版に置き換え）')))
    expectNotIn(c, '1回量7錠')
    fireEvent.click(opens[opens.length - 1])
    await waitFor(() => expectIn(c, '第1版（古い版）の中身です。今の処方ではありません。'))
    expectIn(c, '7錠')
    expect(calls.filter(isVersions)[0].path).toBe('/api/prescriptions/rx-p-1/versions')
    noDialog()
  })

  it('版の一覧を読めないときは、古い版がないと読ませない文と［読み直す］を出し、読み直せば出る', async () => {
    const w = world({ rxs: [rx(p1, undefined, { versions: [ver('rx-p-1', 1), ver('rx-p-1', 2)] })] })
    w.hooks.push({ when: isVersions, reply: () => problem(500, 'x') })
    serve(w)
    show()
    await openRx()
    const c = await card()
    fireEvent.click(buttonIn(c, '古い版を見る'))
    await waitFor(() => expectIn(c, '古い版を読み込めませんでした。［読み直す］を押してください（古い版がないという意味ではありません）。'))
    fireEvent.click(buttonIn(c, '読み直す'))
    await waitFor(() => expectIn(c, '訂正済み（第2版に置き換え）'))
  })
})

describe('REQ-405 #1071 写す所の「訂正中」（14.12。PC-V18 の (2) と「元を見る」だけ。(1) の前回の処方と (3) の選んで開いた行は、今の画面にまだないので確かめていない。HZ-141）', () => {
  const both = () => world({ rxs: [rx(p1, undefined, { draft: draft(2) }), rx(p1, 'rx-b', { versions: [ver('rx-b', 1, { lines: [line(1, 'ZX0020', drugZ)] })] })] })

  it('PC-V18 (2)：段P2 で、訂正中の処方の行に「訂正中」「訂正する前の内容です」が出て、訂正中でない処方の行には出ない。写すことは止めない', async () => {
    const w = both()
    const calls = serve(w)
    show()
    await openRx()
    fireEvent.click(await within(panel()).findByRole('button', { name: '前回の処方を写す' }))
    const rowOf = (drug: string) => waitFor(() => {
      const rows = within(panel()).getAllByRole('row').filter((r) => textOf(r).includes(squeeze(drug)) && within(r).queryByRole('button', { name: 'この処方を写す' }) !== null)
      expect(rows).toHaveLength(1)
      return rows[0]
    })
    expectNotIn(await rowOf(drugZ), '訂正中')
    expectNotIn(await rowOf(drugZ), '訂正する前の内容です')
    expect(calls.filter(isSources)[0].path).toBe('/api/encounters/e-p-1/prescription-sources')
    const row = await rowOf(drugX)
    expectIn(row, '訂正中')
    expectIn(row, '訂正する前の内容です')
    expect(disabled(buttonIn(row, 'この処方を写す'))).toBe(false)
  })

  it('PC-V18（「元を見る」）：写した元が訂正中の下書きだけに「訂正中」「訂正する前の内容です」が出る', async () => {
    const w = world({ rxs: [rx(p1, 'rx-x', { draft: draft(2) }), rx(p1, 'rx-new', { versions: [], copiedFrom: 'rx-x-v1', draft: draft(1, { lines: [line(1, 'ZX0020', drugZ)] }) })] })
    serve(w)
    show()
    await openRx()
    const c = await card(drugZ)
    fireEvent.click(within(c).getByRole('button', { name: '元を見る' }))
    await waitFor(() => expectIn(c, '訂正する前の内容です'))
    expectIn(c, '訂正中')
    cleanup()
    w.rxs[0].draft = null
    show()
    await openRx()
    const plain = await card(drugZ)
    fireEvent.click(within(plain).getByRole('button', { name: '元を見る' }))
    await settle()
    expectNotIn(plain, '訂正する前の内容です')
  })
})

describe('REQ-511 #1071 印刷の後の訂正・取消を、診察画面でその直後に知らせる（17.5「訂正の確定の直後」。#996 から移した6本。PC-V12、HZ-560・HZ-561）', () => {
  // 「（第1回）」は、8.1 を読めるときだけ入る（17.5）。続く文は、版と操作で分ける
  const OLD_PAPER = '古い版の紙になりました。'
  const AFTER = {
    outside: '新しい紙を刷るか出さないかを決めてください。',
    inside: '院内処方になったので、新しい処方箋は刷りません。患者がすでに薬局で薬を受け取っていると、院内の薬と二重に渡ります。院内の薬を渡す前に、薬局で受け取っていないかを確かめ、古い紙の始末を医事職員に頼んでください。',
    cancelled: '古い紙の始末を医事職員に頼んでください。',
  }
  const kinds = [
    ['院外のまま訂正を確定した', 'outside'],
    ['院内へ訂正を確定した', 'inside'],
    ['取消にした', 'cancelled'],
  ] as const

  async function run(kind: keyof typeof AFTER, affected: boolean): Promise<Call[]> {
    const w = kind === 'cancelled' ? world() : withDraft({ dispensing: kind })
    w.rxs[0].printed = affected
    w.visits[0].status = 'examination_finished'
    const calls = serve(w)
    show()
    await openRx()
    if (kind === 'cancelled') {
      await cancelRx('other') // 診察終了の受付なので、確かめのチェックも入れる（fillCancel）
      await waitFor(() => expect(calls.filter(isCancel)).toHaveLength(1))
      expect(calls.find(isCancel)!.body).toMatchObject({ ...ctx, versionId: 'rx-p-1-v1' })
    } else {
      sendCorrection(await openCorrectionConfirm())
      await waitFor(() => expect(calls.filter(isFinalize)).toHaveLength(1))
      expect(calls.find(isFinalize)!.path).toBe('/api/prescriptions/rx-p-1/finalize')
    }
    return calls
  }

  it.each(kinds)('HZ-560・HZ-561：刷った後に%s直後（printedSlipAffected が真）、診察画面にその操作に合う文だけが出て、確かめの窓を重ねず、［処方箋の画面を開く］でその患者・受付の処方箋の画面が開く', async (_, kind) => {
    const calls = await run(kind, true)
    await waitFor(() => expect(screenText()).toMatch(new RegExp(`この処方の処方箋(（第[0-9]+回）)?は${OLD_PAPER}${AFTER[kind]}`)))
    // できない操作を頼まない（17.5）：ほかの操作の文が混ざらない
    if (kind !== 'outside') expect(screenText()).not.toContain(AFTER.outside)
    if (kind !== 'inside') expect(screenText()).not.toContain('院内処方になったので')
    expect(screen.queryByRole('dialog')).toBeNull()

    fireEvent.click(screen.getByRole('button', { name: '処方箋の画面を開く' }))
    await screen.findByRole('heading', { name: '処方箋' })
    await waitFor(() => expectIn(screen.getByRole('region', { name: /この受付の院外処方/ }), '刷れない理由'))
    expect(calls.filter(isSlips(p1)).length).toBeGreaterThan(0)
    expect(calls.filter(isSlips(p1b))).toHaveLength(0)
  })

  it.each(kinds)('HZ-560・HZ-561：%sが、古くなった紙がない（printedSlipAffected が偽）なら、紙の文も［処方箋の画面を開く］も出さない', async (_, kind) => {
    await run(kind, false)
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await settle()
    expect(screenText()).not.toContain(OLD_PAPER)
    expect(screenText()).not.toContain('院内処方になったので')
    expect(screen.queryByRole('button', { name: '処方箋の画面を開く' })).toBeNull()
  })
})

describe('REQ-405 #1071 訂正・取消のどの要求も、開いている患者の受付の処方だけに向く（種 1071 の乱数順。HZ-007 のうち訂正の作成・破棄・取消の宛先だけ）', () => {
  // 患者の切り替え・訂正を始める・破棄・取消・一覧の応答の遅れを乱数で並べ、どの時点でも、送った要求の患者・受付・処方が、そのとき開いていた患者のものであることを確かめる。
  it('どの順番でも、書き込みの要求の宛先は、そのとき開いている患者の受付の処方で、もう一方の患者の処方は変わらない', async () => {
    let seed = 1071
    const next = (n: number) => {
      seed = (seed * 48271) % 2147483647
      return seed % n
    }
    const w = world({ rxs: [rx(p1), rx(p1b)] })
    const calls = serve(w)
    show()
    let open = p1
    await openRx(open)
    const log: string[] = []
    const mine = () => w.rxs.find((r) => r.encounterId === `e-${open.patientId}` && r.cancellation === null)
    for (let i = 0; i < 24; i++) {
      const before = JSON.stringify(w.rxs.filter((r) => r.encounterId !== `e-${open.patientId}`))
      const from = calls.length
      const at = open
      const act = ['switch', 'start', 'discard', 'cancel', 'slow-switch'][next(5)]
      log.push(`${act}:${at.patientId}`)
      const r = mine()
      if (act === 'switch') {
        open = open === p1 ? p1b : p1
        await openRx(open)
      } else if (act === 'slow-switch') {
        const h = hold(isRxList(open === p1 ? p1b : p1))
        w.hooks.push(h)
        const target = open === p1 ? p1b : p1
        await openExam(target)
        await openRx(at)
        h.release()
        await settle(5)
      } else if (act === 'start' && r !== undefined && r.draft === null) {
        await startCorrection()
      } else if (act === 'discard' && r?.draft != null) {
        fireEvent.click(await within(panel()).findByRole('button', { name: '訂正の下書きを破棄する' }))
        fireEvent.click(buttonIn(await screen.findByRole('dialog', { name: '訂正の下書きを破棄する' }), '破棄する'))
        await waitFor(() => expect(r.draft).toBeNull())
      } else if (act === 'cancel' && r !== undefined && r.draft === null) {
        await cancelRx()
        await waitFor(() => expect(r.cancellation).not.toBeNull())
        // 次の操作のため、新しい処方を1件確定しておく（サーバーの側だけ）
        w.rxs.push(rx(open, `rx-${open.patientId}-${i}`))
        await openRx(open)
      }
      await settle(0)
      const at_ = `種 1071、操作 ${log.join(' → ')}`
      for (const c of calls.slice(from).filter((x) => x.path.startsWith('/api/prescriptions/') && x.method !== 'GET')) {
        expect(c.body, at_).toMatchObject({ patientId: at.patientId, encounterId: `e-${at.patientId}` })
        expect(c.path, at_).toContain(`rx-${at.patientId}`)
      }
      expect(JSON.stringify(w.rxs.filter((x) => x.encounterId !== `e-${at.patientId}`)), at_).toBe(before)
    }
    expect(calls.filter(isStart).length).toBeGreaterThan(1)
    expect(calls.filter(isCancel).length).toBeGreaterThan(1)
  }, 30000)
})
