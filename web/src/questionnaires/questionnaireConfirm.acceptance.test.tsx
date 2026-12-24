// #546（問診の画面。リスクA）の実装前の受入テスト：確認済みにする窓と確認の状態（V-QI-03・V-QI-06・V-QI-09。docs/specs/questionnaire-intake.md 17.6・17.7）。qa が書いた。
// 窓の中で患者と実行のボタンが留まること（V-QI-06 の画面の大きさの項目）は、画面の試験では測れないので通し試験（web/e2e/questionnaire.e2e.ts）で見る。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import {
  ack, answer, asClerk, asNurse, callsTo, clerk, confirmation, disabled, entry, footButton, history, image, jst, look, nav, nurse, once, openConfirm, openQuestionnaire, passMinute, penicillin, problem, questionnaire, run, serve, show, shownImages,
  state, unansweredOf, type Json,
} from './testkit.test'

const confirmations = /\/confirmations$/
const two = () => [image('img-a'), image('img-b', { attachedAt: jst('09:59') })]
const row = (dialog: HTMLElement, item: string) => within(dialog).getByRole('row', { name: new RegExp(`^${item}`) }).textContent ?? ''

describe('V-QI-06・UI-5：確認済みにする窓は、患者・内容・見比べを確かめてから押せる', () => {
  it('対象の患者の枠（氏名・カナ・患者ID・生年月日と年齢）と内容の全部を出し、最初のフォーカスは［やめる］。チェックなしでは押せず、入れて押すと、画面に出した変更の番号で1回だけ送り、「確認済み」と確かめた職員・日時が出る', async () => {
    const server = serve({ 'e-1': questionnaire('q-1', penicillin, { images: [image('img-a')], changeNumber: 5 }) })
    show(asNurse)
    await openQuestionnaire('e-1')
    expect(state().textContent).toContain('未確認')
    await look(1)
    const dialog = await openConfirm()
    for (const text of ['春子', 'ハルコ', '0000101', '1958/03/14', '68歳']) expect(dialog.textContent).toContain(text)
    expect(document.activeElement).toBe(run(dialog, 'やめる'))
    // 内容：未入力は「未入力」と書き、「なし」と読ませない（HZ-610）
    expect(row(dialog, 'アレルギー')).toContain('ペニシリン（発疹）')
    expect(row(dialog, '主訴')).toContain('のどが渇く')
    for (const item of ['服用中の薬', '症状が始まった時期']) {
      expect(row(dialog, item)).toContain('未入力')
      expect(row(dialog, item)).not.toContain('なし')
    }
    expect(disabled(run(dialog, '確認済みにする'))).toBe(true)
    expect(dialog.textContent).toContain('確認済みにできない理由：画像の氏名・生年月日を確かめていません。')
    fireEvent.click(ack(dialog))
    const go = run(dialog, '確認済みにする')
    fireEvent.click(go)
    fireEvent.click(go) // 二度押し
    await waitFor(() => expect(state().textContent).toContain('確認済み'))
    expect(callsTo(server, 'POST', confirmations)).toHaveLength(1)
    expect(callsTo(server, 'POST', confirmations)[0]!.body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', expectedChangeNumber: 5, requestId: expect.any(String) })
    expect(state().textContent).not.toContain('未確認')
    expect((await screen.findAllByText(/確認済み：架空 看子（看護師）/))[0]!.textContent).toContain('10:04')
  })

  it('(a)(b) HZ-604：まだ見ていない画像があるとチェックを押せず、何枚目かを書く。2枚目を画像の枠に出してから開き直すと押せる', async () => {
    serve({ 'e-1': questionnaire('q-1', penicillin, { images: two() }) })
    show(asNurse)
    await openQuestionnaire('e-1')
    await look(1)
    expect(within(screen.getByRole('group', { name: '画像の選び' })).getByRole('button', { name: /2枚目/ }).textContent).toContain('まだ見ていない')
    const dialog = await openConfirm()
    expect(ack(dialog).disabled).toBe(true)
    expect(disabled(run(dialog, '確認済みにする'))).toBe(true)
    expect(dialog.textContent).toContain('まだ見ていない画像があります（2枚目）')
    expect(row(dialog, '画像')).toMatch(/2枚目[^枚]*まだ見ていない/)
    fireEvent.click(run(dialog, 'やめる'))
    await look(2)
    const again = await openConfirm()
    expect(ack(again).disabled).toBe(false)
    expect(again.textContent).not.toContain('まだ見ていない')
  })

  it('HZ-604：読み込めなかった画像は「見た」に数えない', async () => {
    const server = serve({ 'e-1': questionnaire('q-1', penicillin, { images: [image('img-a')] }) })
    server.first = (c) => (c.path.endsWith('/content') ? problem(500, 'internal-error') : undefined)
    show(asNurse)
    await openQuestionnaire('e-1')
    expect(await screen.findByText(/この画像を読み込めませんでした。/)).toBeTruthy()
    const dialog = await openConfirm()
    expect(ack(dialog).disabled).toBe(true)
    expect(dialog.textContent).toContain('まだ見ていない画像があります（1枚目）')
  })

  it('(e) HZ-604：チェックを入れた後に別の職員が画像を足して 409 になると、自動で送り直さず、表を差し替え、チェックを外し、3枚目を見るまで押せない', async () => {
    const q = questionnaire('q-1', penicillin, { images: two() })
    const server = serve({ 'e-1': q })
    show(asNurse)
    await openQuestionnaire('e-1')
    await look(1)
    await look(2)
    const dialog = await openConfirm()
    fireEvent.click(ack(dialog))
    server.at['e-1'].questionnaire = { ...q, changeNumber: 4, images: [...two(), image('img-c', { attachedAt: jst('10:06') })], lastChangeKind: 'image_attached', lastChangedAt: jst('10:06') }
    fireEvent.click(run(dialog, '確認済みにする'))
    await waitFor(() => expect(dialog.textContent).toContain('新しい画像（3枚目）を、まだ見ていません'))
    expect(callsTo(server, 'POST', confirmations)).toHaveLength(1)
    expect(ack(dialog).checked).toBe(false)
    expect(ack(dialog).disabled).toBe(true)
    expect(disabled(run(dialog, '確認済みにする'))).toBe(true)
    expect(row(dialog, '画像')).toContain('3枚')
    fireEvent.click(run(dialog, 'やめる'))
    await look(3)
    const again = await openConfirm()
    expect(ack(again).checked).toBe(false)
    fireEvent.click(ack(again))
    fireEvent.click(run(again, '確認済みにする'))
    await waitFor(() => expect(callsTo(server, 'POST', confirmations)).toHaveLength(2))
    const [first, second] = callsTo(server, 'POST', confirmations)
    expect(second!.body.expectedChangeNumber).toBe(4)
    expect(second!.body.requestId).not.toBe(first!.body.requestId)
  })

  it('(e) HZ-604：1枚を取り除いて別の1枚を足した差し替え（枚数は同じ）の 409 でも、チェックが外れて押せない', async () => {
    const q = questionnaire('q-1', penicillin, { images: two() })
    const server = serve({ 'e-1': q })
    show(asNurse)
    await openQuestionnaire('e-1')
    await look(1)
    await look(2)
    const dialog = await openConfirm()
    fireEvent.click(ack(dialog))
    server.at['e-1'].questionnaire = { ...q, changeNumber: 5, images: [image('img-a'), image('img-swapped', { attachedAt: jst('10:06') })], removedImageCount: 1, lastChangeKind: 'image_attached', lastChangedAt: jst('10:06') }
    fireEvent.click(run(dialog, '確認済みにする'))
    await waitFor(() => expect(ack(dialog).checked).toBe(false))
    expect(ack(dialog).disabled).toBe(true)
    expect(disabled(run(dialog, '確認済みにする'))).toBe(true)
    expect(dialog.textContent).toContain('2枚目')
    expect(callsTo(server, 'POST', confirmations)).toHaveLength(1)
  })

  it('(f) 書き写しだけが直された 409 では、チェックは外さず、読み直した内容に差し替えて押し直しにする（自動で送り直さない）', async () => {
    const q = questionnaire('q-1', penicillin, { images: [image('img-a')] })
    const server = serve({ 'e-1': q })
    show(asNurse)
    await openQuestionnaire('e-1')
    await look(1)
    const dialog = await openConfirm()
    fireEvent.click(ack(dialog))
    const changed = [answer('allergies', 'no'), answer('chief_complaint', null, 'のどが渇く')]
    server.at['e-1'].questionnaire = { ...q, changeNumber: 4, entry: entry(changed, { versionNumber: 2, enteredAt: jst('10:06') }), lastChangedAt: jst('10:06') }
    fireEvent.click(run(dialog, '確認済みにする'))
    await waitFor(() => expect(row(dialog, 'アレルギー')).toContain('なし'))
    expect(dialog.textContent).toMatch(/問診が、あなたが画面を開いた後に変わりました（10:06/)
    expect(ack(dialog).checked).toBe(true)
    expect(callsTo(server, 'POST', confirmations)).toHaveLength(1)
    expect(state().textContent).toContain('未確認')
    fireEvent.click(run(dialog, '確認済みにする'))
    await waitFor(() => expect(callsTo(server, 'POST', confirmations)).toHaveLength(2))
    expect(callsTo(server, 'POST', confirmations)[1]!.body.expectedChangeNumber).toBe(4)
  })

  it('途中で通信が切れて結果が分からないとき、「確認済み」と出さず、もう一度押すと同じ requestId で送る', async () => {
    const server = serve({ 'e-1': questionnaire('q-1', penicillin) })
    once(server, 'POST', confirmations, () => Promise.reject(new TypeError('offline')))
    show(asNurse)
    await openQuestionnaire('e-1')
    const dialog = await openConfirm()
    // 画像のない問診ではチェックを出さない
    expect(within(dialog).queryByRole('checkbox')).toBeNull()
    fireEvent.click(run(dialog, '確認済みにする'))
    await waitFor(() => expect(within(document.body).queryAllByRole('alert').length).toBeGreaterThan(0))
    expect(state().textContent).toContain('未確認')
    const again = screen.queryByRole('dialog', { name: '問診を確認済みにする' }) ?? (await openConfirm())
    fireEvent.click(within(again).getAllByRole('button').filter((b) => b.textContent !== 'やめる').at(-1)!)
    await waitFor(() => expect(callsTo(server, 'POST', confirmations)).toHaveLength(2))
    const [first, second] = callsTo(server, 'POST', confirmations)
    expect(second!.body.requestId).toBe(first!.body.requestId)
  })

  it('画像も書き写しもない問診は「問診票（中身なし）」で、確認済みにできない', async () => {
    serve({ 'e-1': questionnaire('q-1', null) })
    show(asNurse)
    await openQuestionnaire('e-1')
    expect(await screen.findByText(/問診票（中身なし）/)).toBeTruthy()
    expect(footButton('確認済みにする').disabled).toBe(true)
  })

  it('保存していない書き写しがあるあいだは、確認済みにできない（保存すると押せます）', async () => {
    serve({ 'e-1': questionnaire('q-1', penicillin) })
    show(asNurse)
    await openQuestionnaire('e-1')
    expect(footButton('確認済みにする').disabled).toBe(false)
    fireEvent.change(screen.getByRole('textbox', { name: '主訴' }), { target: { value: 'だるい' } })
    expect(footButton('確認済みにする').disabled).toBe(true)
    expect(screen.getByText(/書き写しを保存すると押せます。/)).toBeTruthy()
    expect(screen.getByText(/保存していない入力があります。/)).toBeTruthy()
  })
})

// ---- 確認済みのあとの変更 ----

const after = [answer('allergies', 'no'), answer('chief_complaint', null, 'のどが渇く')]
/** 看護師が確認済み（番号3）にした後、医事職員がアレルギーを「なし」に直し（4）、画像を1枚取り除き（5）、別の1枚を添付した（6）。枚数は2枚のまま。 */
function changed(): { q: Json; h: Json } {
  const q = questionnaire('q-1', after, {
    changeNumber: 6, entry: entry(after, { versionNumber: 2, enteredAt: jst('10:11') }), images: [image('img-a'), image('img-c', { attachedAt: jst('10:13') })], removedImageCount: 1,
    lastChangeKind: 'image_attached', lastChangedAt: jst('10:13'), confirmation: confirmation('changed-after-confirmation', 3, penicillin),
  })
  const h = history(q, {
    changes: [
      { changeNumber: 1, kind: 'linked', at: jst('09:57'), by: clerk }, { changeNumber: 2, kind: 'image_attached', at: jst('09:58'), by: clerk }, { changeNumber: 3, kind: 'entry_saved', at: jst('09:58'), by: clerk },
      { changeNumber: 4, kind: 'entry_saved', at: jst('10:11'), by: clerk }, { changeNumber: 5, kind: 'image_removed', at: jst('10:12'), by: nurse }, { changeNumber: 6, kind: 'image_attached', at: jst('10:13'), by: clerk },
    ],
    confirmations: [{ confirmedThroughChangeNumber: 3, confirmedAt: jst('10:04'), confirmedBy: nurse, confirmedProfession: 'nurse' }],
    entries: [
      { ...entry(penicillin), changeNumber: 3, unansweredStandardKinds: unansweredOf(penicillin), correctionReason: null },
      { ...entry(after, { versionNumber: 2, enteredAt: jst('10:11') }), changeNumber: 4, unansweredStandardKinds: unansweredOf(after), correctionReason: '紙の丸の読み違い' },
    ],
    images: [
      { ...image('img-a'), changeNumber: 2, removal: null, transferred: false },
      { ...image('img-b'), removal: { reasonKind: 'unreadable', reason: null, disposition: null, removedAt: jst('10:12'), removedBy: nurse, changeNumber: 5 }, transferred: false },
      { ...image('img-c', { attachedAt: jst('10:13') }), removal: null, transferred: false },
    ],
  })
  return { q, h }
}
function serveChanged(over: Json = {}) {
  const { q, h } = changed()
  const server = serve({ 'e-1': { ...q, ...over } })
  server.histories['q-1'] = h
  return server
}
const box = () => screen.findByRole('region', { name: '確認済みのあとの変更' })

describe('V-QI-03・HZ-612：確認済みのあとに変わった問診は「未確認（変更あり）」で、何が変わったかを並べて見せる', () => {
  it('見出しの行・左の列・書き写しの面のどこにも「確認済み」とだけは出さない。変更の表はアレルギーが先頭で、確認済みの時点と今の値、枚数が同じでも画像の「差し替え」、直した職員と理由が出る', async () => {
    serveChanged()
    show(asNurse)
    await openQuestionnaire('e-1')
    expect(state().textContent).toContain('未確認（変更あり）')
    expect(nav().getByRole('button', { name: /^問診（未確認.*変更あり/ })).toBeTruthy()
    expect(screen.getByText(/前の確認：架空 看子（看護師）/)).toBeTruthy()
    const area = await box()
    const rows = within(area).getAllByRole('row').slice(1).map((r) => r.textContent ?? '')
    expect(rows[0]).toMatch(/^アレルギー/)
    expect(rows[0]).toMatch(/ペニシリン（発疹）.*なし.*変わった/)
    expect(rows.find((r) => r.startsWith('画像'))).toMatch(/差し替え/)
    expect(rows.some((r) => r.startsWith('主訴'))).toBe(false) // 変わった項目だけ
    expect(area.textContent).toContain('紙の丸の読み違い')
    expect(area.textContent).toMatch(/10:12.*画像を取り除いた.*架空 看子/)
  })

  it('確認済みにする窓でも、前の確認からの変更を先頭に出す。前の確認のあとに自分で画像を取り除いた職員には、そのことを書く（V-QI-09 の R1）', async () => {
    serveChanged()
    show(asNurse)
    await openQuestionnaire('e-1')
    const dialog = await openConfirm()
    const rows = within(dialog).getAllByRole('row').slice(1).map((r) => r.textContent ?? '')
    expect(rows[0]).toMatch(/^アレルギー.*変わった.*ペニシリン（発疹）/)
    expect(rows[1]).toMatch(/^画像/)
    expect(dialog.textContent).toMatch(/前の確認のあとの変更（画像を取り除いた 10:12）は、あなた（架空 看子）が行いました。/)
  })

  it('60秒ごとの読み直しで変更の番号が進んだら、変更の表を古いまま見せず、［読み直す］を促す。読み直しの間は履歴の口を呼ばない（ADR-0032 の決定4）', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true, now: new Date(jst('10:30')) })
    const server = serveChanged()
    show(asNurse)
    await openQuestionnaire('e-1')
    await box()
    const before = callsTo(server, 'GET', /\/history$/).length
    const q = server.at['e-1'].questionnaire!
    server.at['e-1'].questionnaire = { ...q, changeNumber: 7, images: [...(q.images as Json[]), image('img-d', { attachedAt: jst('10:20') })], lastChangedAt: jst('10:20') }
    await passMinute()
    expect(await screen.findByText(/問診が変わりました（10:20、画像を添付した）/)).toBeTruthy()
    expect(screen.queryByRole('row', { name: /ペニシリン（発疹）.*変わった/ })).toBeNull()
    expect(callsTo(server, 'GET', /\/history$/)).toHaveLength(before)
    expect(callsTo(server, 'GET', /\/refresh$/).length).toBeGreaterThan(0)
    server.histories['q-1'] = { ...server.histories['q-1'], changeNumber: 7 }
    fireEvent.click(screen.getAllByRole('button', { name: '読み直す' })[0]!)
    await waitFor(() => expect(callsTo(server, 'GET', /\/history$/).length).toBeGreaterThan(before))
    expect(await screen.findByRole('row', { name: /ペニシリン（発疹）.*変わった/ })).toBeTruthy()
  })

  it('履歴を読めないときは、「変わっていない」と読ませず、確認の状態は「未確認（変更あり）」のまま（臨床安全 R5）', async () => {
    const server = serveChanged()
    server.first = (c) => (c.path.endsWith('/history') ? problem(500, 'internal-error') : undefined)
    show(asNurse)
    await openQuestionnaire('e-1')
    await waitFor(() => expect(callsTo(server, 'GET', /\/history$/).length).toBeGreaterThan(0))
    await waitFor(() => expect(screen.getByRole('main').textContent).toMatch(/読み込めませんでした/))
    expect(state().textContent).toContain('未確認（変更あり）')
    expect(screen.getByRole('main').textContent).not.toMatch(/変わっていません/)
    expect(shownImages()).toEqual(['img-a'])
  })
})

describe('V-QI-09・HZ-613：書き写した職員と確かめた職員が同じことを、止めずに見せる', () => {
  const mark = () => screen.queryAllByText('書き写しと同じ職員')
  it.each([
    ['確かめた時点の書き写しの職員が、確かめた職員と同じ', { confirmedEntryEnteredBy: nurse }, true],
    ['確かめた職員が、範囲の中で画像を取り除いた・移した（confirmedByAlsoChanged）', { confirmedByAlsoChanged: true }, true],
    ['どちらでもない（表示名だけが同じ別の職員）', { confirmedEntryEnteredBy: { staffId: 'n-9', displayName: nurse.displayName } }, false],
  ])('確認の状態の行の印：%s', async (_, over, shown) => {
    serve({ 'e-1': questionnaire('q-1', penicillin, { confirmation: confirmation('confirmed', 3, penicillin, over) }) })
    show(asClerk)
    await openQuestionnaire('e-1')
    await screen.findByText(/確認済み：架空 看子（看護師）/)
    expect(mark().length > 0).toBe(shown)
  })

  it('窓：押す職員が書き写した本人なら、そのことを書き、押せる。別の職員なら書かない', async () => {
    serve({ 'e-1': questionnaire('q-1', penicillin) })
    const view = show(asClerk)
    await openQuestionnaire('e-1')
    let dialog = await openConfirm()
    expect(dialog.textContent).toContain('この書き写しは、あなた（架空 事務子）が入力しました。')
    expect(disabled(run(dialog, '確認済みにする'))).toBe(false)
    view.unmount()
    show(asNurse)
    await openQuestionnaire('e-1')
    dialog = await openConfirm()
    expect(dialog.textContent).not.toContain('が入力しました。')
  })
})
