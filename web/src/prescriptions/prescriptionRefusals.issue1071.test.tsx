// #1071（リスクA）実装前の受入テスト：訂正の保存・確定が断られたとき、確定の窓の中身と確定される中身、結果が分からない後の確かめ直し
// （docs/specs/prescriptions-ui.md 5節・6節・14.5・14.10、PU-5・PU-11・PU-12、UI-5-2）。実装前の確かめ（PR #1155 の臨床安全）で足りないとされた分。
// 訂正の画面がまだないので、訂正の行は今は落ちる。版1の行は今の画面で動く（落ちるのは、結果が分からない後の 500 と符号のない 400）。
// 設計にないため決めた読み方：
//   (a) 403 は、今のサーバーが保存・確定で返す not-draft-author（6節の文）と、14.10 の表にある not-prescription-author（作成と取消だけが返す）の両方を置く。
//   (b) prescription-context-mismatch の文の「保存していません」は、確定では「確定していません」でもよい。
//   (c) draft-revision-conflict の文は、6節の「あなたが…保存しています」と今の画面の「保存されています」のどちらでもよい。
//   (d) 確定の確かめ直しが 500・符号のない 400 のときの扱いは表にない（「6節のまま」）。確かめ直しの道が残るか、読み直して確定が分かるかのどちらでもよい。
// 架空の患者・職員・薬だけを使う。
import { cleanup, configure, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import {
  buttonIn, CONFIRM, correctionReasonBox, disabled, draft, drugX, focused, hold, isFinalize, isRxList, isSave, json, lost, noDialog, NOW, openCorrectionConfirm, openRx, p1, panel, problem, rx, screenText, seen, sendCorrection, serve, settle,
  show, squeeze, textOf, world,
  type Call, type World,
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

type Kind = '訂正' | '版1'
const kinds: Kind[] = ['訂正', '版1']
/** 訂正の下書き（理由まで書けている）か、版1の下書きのある受付。どちらも2剤で、量は1錠。 */
const worldOf = (kind: Kind): World => world({ rxs: [kind === '訂正' ? rx(p1, undefined, { draft: draft(2) }) : rx(p1, undefined, { versions: [], draft: draft(1) })] })
const versionsAfter = (kind: Kind) => (kind === '訂正' ? 2 : 1)
const doneText = (kind: Kind) => (kind === '訂正' ? 'の訂正を確定しました' : '処方を確定しました（')
const dialogName = (kind: Kind) => (kind === '訂正' ? CONFIRM : '処方を確定する')
async function openConfirm(kind: Kind): Promise<HTMLElement> {
  if (kind === '訂正') return openCorrectionConfirm()
  fireEvent.click(await openButton(kind))
  return screen.findByRole('dialog', { name: dialogName(kind) })
}
const openButton = async (kind: Kind) => {
  const b = await within(panel()).findByRole('button', { name: kind === '訂正' ? '内容を確かめて訂正を確定する' : '内容を確かめて確定する' })
  await waitFor(() => expect(disabled(b)).toBe(false))
  return b
}
const send = (kind: Kind, d: HTMLElement) => (kind === '訂正' ? sendCorrection(d) : fireEvent.click(buttonIn(d, '確定する')))

const amount = () => within(panel()).getAllByRole<HTMLInputElement>('textbox', { name: '量' })[0]
const canType = (e: HTMLInputElement | HTMLTextAreaElement) => !e.readOnly && !e.disabled
/** 1行目（X錠）の量と、訂正の理由を書き換える。欄は離れない（自動の保存を先に走らせない）。読むだけの欄には書かない（ブラウザでは書けないため）。 */
function write(kind: Kind, value: string, reason: string) {
  if (canType(amount())) fireEvent.change(amount(), { target: { value } })
  if (kind === '訂正' && canType(correctionReasonBox(panel()))) fireEvent.change(correctionReasonBox(panel()), { target: { value: reason } })
}
const WRITTEN = '架空の理由：書き換えた後の理由'
const isWrite = (c: Call) => isSave(c) || isFinalize(c)

describe('REQ-405 #1071 訂正の保存・確定が断られた（14.10 と6節の「訂正の保存・確定」。PC-V10、PU-5・PU-11、HZ-136）', () => {
  type Row = [string, (w: World, when: (c: Call) => boolean) => void, (string | RegExp)[]]
  const refuse = (status: number, code: string) => (w: World, when: (c: Call) => boolean) => void w.hooks.push({ when, reply: () => problem(status, code) })
  const MISMATCH = ['この画面は、開いている患者・受付と合いません。', '受付一覧から開き直してください。']
  const CONFLICT = [/この下書きは、別の画面で(あなたが)?.*保存(し|され)ています/, 'この画面の入力は、まだ保存されていません', '保存されている内容に切り替える']
  const DISCARDED = ['この下書きは、別の画面で破棄されています', '処方は第1版のままです']
  const discardedElsewhere = (w: World) => void (w.rxs[0].draft = null)
  const savedElsewhere = (w: World) => void (w.rxs[0].draft!.revision += 1)

  const finalize: Row[] = [
    ['prescription-context-mismatch', refuse(409, 'prescription-context-mismatch'), [...MISMATCH, /(保存|確定)していません/]],
    ['encounter-cancelled', (w) => void (w.visits[0].status = 'cancelled'), ['確定していません。この受付は取り消されています。受付一覧を読み直してください。']],
    ['draft-discarded', discardedElsewhere, DISCARDED],
    ['draft-revision-conflict', savedElsewhere, CONFLICT],
    ['403 not-prescription-author', refuse(403, 'not-prescription-author'), ['確定していません', 'この処方を確定した医師だけが、訂正・取消をできます。']],
    ['403 not-draft-author', refuse(403, 'not-draft-author'), ['この下書きは別の利用者のものなので、保存・確定できません']],
  ]
  const save: Row[] = [
    ['prescription-context-mismatch', refuse(409, 'prescription-context-mismatch'), [...MISMATCH, '保存していません']],
    ['draft-discarded', discardedElsewhere, DISCARDED],
    ['draft-revision-conflict', savedElsewhere, CONFLICT],
    ['403 not-draft-author', refuse(403, 'not-draft-author'), ['この下書きは別の利用者のものなので、保存・確定できません']],
  ]

  /** 断られた後に、どの行でも成り立つこと。 */
  async function refusedButKept(w: World, texts: (string | RegExp)[]) {
    for (const t of texts) await (typeof t === 'string' ? seen(t) : waitFor(() => expect(screenText()).toMatch(t)))
    await settle()
    expect(screenText()).not.toContain('訂正を確定しました')
    expect(w.rxs[0].versions).toHaveLength(1)
    // 今の処方が第1版のままであることが、画面で読める（14.4 のカードの見出しか、14.10 で添える文）
    expect(screenText()).toContain('処方は第1版のままです')
    // 書いた理由と量が残る
    expect(correctionReasonBox(panel()).value).toBe(WRITTEN)
    expect(amount().value).toBe('2')
  }
  /** PU-5・PU-11：この後は、入力・時間の経過（自動の保存は3秒）・ボタンのどれでも、保存と確定の要求が出ない。 */
  async function noMoreWrites(calls: Call[]) {
    const before = calls.filter(isWrite).length
    write('訂正', '4', '架空の理由：断られた後に書いた')
    fireEvent.blur(amount())
    fireEvent.blur(correctionReasonBox(panel()))
    for (const name of ['下書きを保存する', '内容を確かめて訂正を確定する']) {
      const b = within(panel()).queryByRole('button', { name })
      if (b !== null && !disabled(b)) fireEvent.click(b)
    }
    await settle(3500)
    expect(calls.filter(isWrite)).toHaveLength(before)
    noDialog()
  }

  it.each(finalize)('PC-V10（訂正の確定の %s だけ）：断られたことの文が出て、確定したと出ず、処方は第1版のまま、書いた理由と量が残る。続けて確定を押せない', async (code, change, texts) => {
    const w = worldOf('訂正')
    const calls = serve(w)
    show()
    await openRx()
    await openButton('訂正')
    write('訂正', '2', WRITTEN)
    const d = await openConfirm('訂正')
    change(w, isFinalize)
    sendCorrection(d)
    await waitFor(() => expect(calls.filter(isFinalize)).toHaveLength(1))
    await refusedButKept(w, texts)
    await waitFor(noDialog)
    expect(focused()).not.toBe(document.body)
    expect(calls.filter(isFinalize)).toHaveLength(1)
    if (code === 'prescription-context-mismatch') await noMoreWrites(calls)
  }, 15000)

  it.each(save)('PC-V10（訂正の保存の %s だけ）：断られたことの文が出て、保存したと出ず、処方は第1版のまま、書いた理由と量が残る', async (code, change, texts) => {
    const w = worldOf('訂正')
    const calls = serve(w)
    show()
    await openRx()
    await openButton('訂正')
    write('訂正', '2', WRITTEN)
    change(w, isSave)
    const b = buttonIn(panel(), '下書きを保存する')
    await waitFor(() => expect(disabled(b)).toBe(false))
    fireEvent.click(b)
    await waitFor(() => expect(calls.filter(isSave)).toHaveLength(1))
    await refusedButKept(w, texts)
    expect(textOf(panel())).not.toContain('保存しました（')
    expect(calls.filter(isFinalize)).toHaveLength(0)
    if (code === 'prescription-context-mismatch') await noMoreWrites(calls)
  }, 15000)
})

describe('REQ-405 #1071 確定の窓に出た中身と、確定される中身が同じ（5節「開くまで」、14.5、UI-5-2、HZ-136）', () => {
  const FIRST = '架空の理由：押す前に書いた理由'
  const SECOND = '架空の理由：保存を待つ間に書いた理由'
  const waits: [Kind, string, (c: Call) => boolean][] = kinds.flatMap((k): [Kind, string, (c: Call) => boolean][] => [
    [k, '保存の応答', isSave],
    [k, '保存の後の一覧の読み直しの応答', isRxList(p1)],
  ])
  it.each(waits)('UI-5-2（%s。%sを待つ間に欄を書き換えた場合だけ。書き換えるのは量と、訂正では理由も）：窓に出た量（訂正では理由と変更の表も）が、確定された版と同じ。書き換えを止める・保存し直す作りでもよい', async (kind, _, when) => {
    const w = worldOf(kind)
    const calls = serve(w)
    show()
    await openRx()
    const b = await openButton(kind)
    write(kind, '2', FIRST)
    const h = hold(when)
    w.hooks.push(h)
    const before = calls.filter(when).length
    fireEvent.click(b)
    await waitFor(() => expect(calls.filter(when).length).toBeGreaterThan(before))
    write(kind, '3', SECOND)
    h.release()

    // そのまま窓が開くか、開かずに止まるなら押し直す
    const opened = await screen.findByRole('dialog', { name: dialogName(kind) }, { timeout: 1500 }).catch(() => null)
    const d = opened ?? (await openConfirm(kind))
    const shown = textOf(d)
    const rows = within(d).getAllByRole('row').map(textOf).filter((t) => t.includes(squeeze(drugX)))
    const changed = kind === '訂正' ? within(within(d).getAllByRole('table').find((t) => textOf(t).includes('第1版（元）'))!).getAllByRole('row').map(textOf).filter((t) => t.includes(squeeze(drugX))) : []
    send(kind, d)
    await seen(doneText(kind))

    expect(w.rxs[0].versions).toHaveLength(versionsAfter(kind))
    const done = w.rxs[0].versions[versionsAfter(kind) - 1]
    const finalized = (done.lines[0].dose as { amount: string }).amount
    expect(['2', '3']).toContain(finalized)
    const other = finalized === '2' ? '3錠' : '2錠'
    expect(rows.length).toBeGreaterThan(0)
    // 1日量（1回量の2倍）は 4錠か 6錠なので、もう一方の1回量とは重ならない
    for (const r of rows) {
      expect(r).toContain(`${finalized}錠`)
      expect(r).not.toContain(other)
    }
    if (kind === '訂正') {
      expect(changed).toHaveLength(1)
      expect([FIRST, SECOND]).toContain(done.correctionReason)
      expect(shown).toContain(squeeze(done.correctionReason))
      expect(shown).not.toContain(squeeze(done.correctionReason === FIRST ? SECOND : FIRST))
    }
  }, 15000)
})

describe('REQ-404・REQ-405 #1071 確定の結果が分からない後の確かめ直しで、確定できなかったと言い切らない（6節、14.10、PU-12。版1は main に前からある問題）', () => {
  const NOT_DONE = ['確定できませんでした', '確定していません', '保存できませんでした', '処方は変わっていません']
  /** 最初の確定はサーバーに届いて確定したが、応答だけが失われた。 */
  async function unknown(kind: Kind) {
    const w = worldOf(kind)
    w.hooks.push({ when: isFinalize, reply: (go) => { go(); return lost() } })
    const calls = serve(w)
    show()
    await openRx()
    send(kind, await openConfirm(kind))
    await screen.findByRole('button', { name: '確定されたか確かめる' })
    expect(w.rxs[0].versions).toHaveLength(versionsAfter(kind))
    return { w, calls }
  }
  const again = () => screen.queryByRole('button', { name: '確定されたか確かめる' })

  const undecided: [string, () => Response][] = [
    ['500', () => problem(500, 'x')],
    ['503', () => problem(503, 'commit-outcome-unknown')],
    ['送れない', lost],
    ['符号のない 400（偽造リクエスト対策など、確定の判定より前の断り）', () => json({ status: 400 }, 400)],
  ]
  it.each(kinds.flatMap((k) => undecided.map(([name, reply]): [Kind, string, () => Response] => [k, name, reply])))('PC-V11（%sの確定の確かめ直しの答え：%s だけ）：確定できなかったと言い切らず、確かめ直しの道か読み直した一覧で、確定されていたことが分かる。確定は1回だけ', async (kind, _, reply) => {
    const { w, calls } = await unknown(kind)
    w.hooks.push({ when: isFinalize, reply })
    fireEvent.click(again()!)
    await waitFor(() => expect(calls.filter(isFinalize)).toHaveLength(2))
    await settle(100)
    for (const t of NOT_DONE) expect(screenText()).not.toContain(t)
    const b = again()
    if (b !== null) {
      fireEvent.click(b)
      await seen(doneText(kind))
    }
    const sent = calls.filter(isFinalize)
    for (const c of sent) expect(c.body).toEqual(sent[0].body)
    await waitFor(() => expect(textOf(panel())).toContain(kind === '訂正' ? '訂正あり（第2版。' : 'この受付の確定した処方（1件）'))
    expect(w.rxs[0].versions).toHaveLength(versionsAfter(kind))
  })

  // サーバーは、この3つを「同じ requestId の確定があるか」より先に判定する（FinalizeCoreAsync・認可）。最初の確定がなかったとは決まらない
  const before: [string, () => Response][] = [
    ['権限の 403', () => problem(403, 'forbidden')],
    ['encounter-cancelled', () => problem(409, 'encounter-cancelled')],
    ['prescription-context-mismatch', () => problem(409, 'prescription-context-mismatch')],
  ]
  it.each(kinds.flatMap((k) => before.map(([name, reply]): [Kind, string, () => Response] => [k, name, reply])))('PC-V11（%sの確定の確かめ直しの答え：%s だけ。言い切らないことだけで、出す文は照らさない）：確定できなかったとも、確定したとも言い切らない', async (kind, _, reply) => {
    const { w, calls } = await unknown(kind)
    w.hooks.push({ when: isFinalize, reply })
    fireEvent.click(again()!)
    await waitFor(() => expect(calls.filter(isFinalize)).toHaveLength(2))
    await settle(100)
    for (const t of [...NOT_DONE, doneText(kind)]) expect(screenText()).not.toContain(squeeze(t))
  })
})
