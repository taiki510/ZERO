// 文書を書く画面（#550 の E2a、PR #1318）の、画面の確認（U1〜U6）と動作確認（Q1・R1）の指摘の直しを守る試験。実装者が書いた。架空のデータだけを使う。
// 知らせの置き場（UI-6-9・UI-4-7）、誤りの形（VD-5-4）、フォーカスの行き先（UI-7-6・UI-7-9）、状態の札（UI-4-1）、候補の「今の値」（20.5）、確定の窓の知らせ（20.7）。
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import {
  box, candidate, candidatesRead, checkButton, copyCheck, copyPost, dateBox, discardPost, docPane, doctorSession, documentRead, earlier, ELSEWHERE, finalizeDialog, finalizePost, insert, json, listRead, openDocTab, openExam, openFinalize, openRef, openWriting, orders, page, pause, plan, press, pressable, refPane, row,
  saveButton, savePut, server500, sheet, squeeze, start, stop, type, waitPage, type Cell, type Desk, type Doc, type Json,
} from './documentKit.test'

vi.setConfig({ testTimeout: 30000 })
afterEach(stop)

const mine = (cells: Record<string, Cell> = {}, over: Partial<Doc> = {}): Doc => plan('doc-1', { cells: { main_disease: { selected: ['diabetes'] }, goal: { text: '架空の今回の目標' }, ...cells }, ...over })
const change = (text = '架空の行動の文') => type(box('行動の目標'), text)
/** 本物のブラウザと同じように、フォーカスを置いてから押す（jsdom の click はフォーカスを動かさない）。 */
function hit(name: string | RegExp, within_: HTMLElement = document.body): HTMLElement {
  const b = within(within_).getByRole('button', { name })
  expect(pressable(b), `［${String(name)}］を押せない`).toBe(true)
  b.focus()
  fireEvent.click(b)
  return b
}
const focusOn = (el: () => HTMLElement | null) => waitFor(() => expect(document.activeElement).toBe(el()))
const notices = () => sheet().querySelector<HTMLElement>('[data-focus="notice"]')
const selectedTab = () => within(refPane()).getByRole('tab', { selected: true })
const heads = () => squeeze(sheet().firstElementChild?.textContent)
const templatesRead = (c: { path: string }) => c.path === '/api/document-templates'

/** 差し込みと同じ出所をもう一度値なしで送ると、本物のサーバーは差し込んだ値に戻す（DocumentService.Draft.cs）。偽のサーバーをそれに合わせる。 */
function likeServer(desk: Desk): void {
  const send = desk.fetch
  Object.assign(desk, {
    fetch: async (input: RequestInfo | URL, init?: RequestInit) => {
      const again = init?.method === 'PUT' && typeof init.body === 'string' ? ((JSON.parse(init.body) as Json).fields as Json[] | undefined)?.filter((f) => f.source != null && f.value == null) : undefined
      const d = desk.docs.find((x) => String(input).includes(`/documents/${x.documentId}/draft`))
      const before = again?.filter((f) => d?.cells[f.fieldKey as string]?.source === (f.source as Json).sourceId)
      const r = await send(input, init)
      if (r.ok) for (const f of before ?? []) d!.cells[f.fieldKey as string]!.value = desk.sources.find((s) => s.sourceId === (f.source as Json).sourceId)!.value
      return r
    },
  })
}

async function failSave(d: Desk): Promise<void> {
  d.answer(savePut, server500)
  change()
  hit('下書きを保存する')
  await waitPage('保存できていません')
}
async function conflict(d: Desk): Promise<void> {
  d.savedElsewhere('doc-1')
  change()
  hit('下書きを保存する')
  await waitFor(() => expect(within(sheet()).queryByRole('button', { name: '保存されている内容と見比べる' })).not.toBeNull())
}
async function unknownFinalize(d: Desk, effect: boolean): Promise<void> {
  d.lose(finalizePost, effect)
  const dialog = await openFinalize()
  press('確定する', dialog)
  await waitFor(() => expect(within(finalizeDialog()!).queryByRole('button', { name: '確定されたか確かめる' })).not.toBeNull())
  hit('閉じる', finalizeDialog()!)
  await waitFor(() => expect(finalizeDialog()).toBeNull())
}

describe('HZ-104・HZ-110 U1 知らせと、その中の操作は、欄と一緒に送られる区画の外に置く（下の欄を書いていても見える。UI-6-9・UI-4-7）', () => {
  const outside = (at: HTMLElement | null) => {
    expect(at).not.toBeNull()
    expect(sheet().contains(at)).toBe(true)
    expect(at!.closest('[data-part="document-fields"]')).toBeNull()
    expect(box('指導の内容').closest('[data-part="document-fields"]')).not.toBeNull()
  }
  it('保存の失敗', async () => {
    const desk = start([mine()])
    await openWriting()
    await failSave(desk)
    await waitFor(() => outside(notices()))
  })
  it('別の画面の保存との重なり：［保存されている内容と見比べる］', async () => {
    const desk = start([mine()])
    await openWriting()
    await conflict(desk)
    outside(within(sheet()).getByRole('button', { name: '保存されている内容と見比べる' }))
  })
  it('確定の結果が分からない間：［確定されたか確かめる］', async () => {
    const desk = start([mine()])
    await openWriting()
    await unknownFinalize(desk, false)
    outside(within(sheet()).getByRole('button', { name: '確定されたか確かめる' }))
  })
  it('確定の前の読み直しの失敗', async () => {
    const desk = start([mine()])
    await openWriting()
    desk.answer(documentRead, server500)
    fireEvent.click(checkButton())
    await waitFor(() => outside(notices()))
    expect(finalizeDialog()).toBeNull()
  })
})

describe('HZ-110 U2 誤りは、共通の欄の形（枠・すぐ下の文・aria-invalid）で出す（VD-5-4）', () => {
  /** 共通の欄（TextField・TextArea）は、誤りの文を aria-describedby で結ぶ。 */
  const described = (el: HTMLElement) => (el.getAttribute('aria-describedby') ?? '').split(' ').map((id) => squeeze(document.getElementById(id)?.textContent)).join('|')
  it('値・日付・何回目・長い文：誤りの欄だけが aria-invalid になり、直し方の文が読み上げに結ばれる', async () => {
    start([mine()])
    await openWriting()
    type(box('体重'), 'ごじゅう')
    expect(box('体重').getAttribute('aria-invalid')).toBe('true')
    expect(described(box('体重'))).toContain('数字と小数点')
    type(box('記入日'), '2099/01/01')
    expect(box('記入日').getAttribute('aria-invalid')).toBe('true')
    expect(described(box('記入日'))).toContain('今日より後の日付は入れられません')
    type(box('指導の内容'), 'あ'.repeat(1001))
    expect(box('指導の内容').getAttribute('aria-invalid')).toBe('true')
    expect(described(box('指導の内容'))).toContain('1000文字まで')
    type(box('初回・継続'), '1')
    expect(box('初回・継続').getAttribute('aria-invalid')).toBe('true')
    expect(described(box('初回・継続'))).toContain('2〜999')
    expect(box('BMI').getAttribute('aria-invalid')).toBeNull()
    // どの欄も共通の部品で作る（枠と誤りの形は TextField.module.css だけが持つ。試験の中のクラス名は「_名前_番号」）
    for (const el of sheet().querySelectorAll('input[type="text"], input:not([type]), textarea')) expect(el.className, el.getAttribute('data-focus') ?? '').toMatch(/(^|\s)_input_/)
  })
  it('画面 R3：「継続」を選んだだけでは誤りにしない。確定できない理由に、空の「何回目」を出す', async () => {
    start([mine({}, { planRound: { kind: 'initial', number: null } })])
    await openWriting()
    fireEvent.click(within(row('初回・継続')).getByRole('radio', { name: /継続/ }))
    const round = await within(row('初回・継続')).findByRole('textbox', { name: '何回目' })
    expect(round.getAttribute('aria-invalid')).toBeNull()
    expect(squeeze(row('初回・継続').textContent)).toContain('2〜999の数字')
    expect(page()).toContain(squeeze('「何回目」が空です'))
    type(round, '3')
    expect(page()).not.toContain(squeeze('「何回目」が空です'))
  })
})

describe('U3 押したボタンが消えても、フォーカスを body に落とさない（UI-7-6）。待つ間に移った先からは奪わない（UI-7-9）', () => {
  /** 療養計画書の様式を2つにする。 */
  const two = (d: Desk) => d.templates.push({ ...d.templates[0]!, templateId: 't-care-2', name: '療養計画書（架空の様式2）' })
  const inTab = async () => {
    await openExam()
    await openDocTab()
  }
  const picker = () => within(docPane()).queryByRole<HTMLSelectElement>('combobox', { name: '作る文書の様式' })

  it.each([['療養計画書を作る'], ['ほかの文書を作る']])('［%s］→ 様式を選ぶ欄、［やめる］→ 開いたボタン', async (name) => {
    start([], (d) => {
      two(d)
      d.templates.push({ ...d.templates[1]!, templateId: 't-letter-2', name: '紹介状（架空の様式2）' })
    })
    await inTab()
    hit(name, docPane())
    await waitFor(() => expect(picker()).not.toBeNull())
    await focusOn(picker)
    hit('やめる', docPane())
    await focusOn(() => within(docPane()).queryByRole('button', { name }))
  })
  it('画面 R1：様式が2つ以上なら「選んでください」から始め、選ぶまで作れない', async () => {
    const desk = start([], two)
    await inTab()
    hit('療養計画書を作る', docPane())
    await waitFor(() => expect(picker()).not.toBeNull())
    expect(picker()!.value).toBe('')
    const make = () => within(docPane()).getByRole('button', { name: 'この様式で作る' })
    expect(pressable(make())).toBe(false)
    fireEvent.change(picker()!, { target: { value: 't-care-2' } })
    expect(pressable(make())).toBe(true)
    fireEvent.click(make())
    await waitFor(() => expect(desk.docs.length).toBe(1))
  })
  it('様式を読む間に別の所へ移っていれば、奪わない', async () => {
    const desk = start([], two)
    await inTab()
    const held = desk.hold(templatesRead)
    hit('療養計画書を作る', docPane())
    await waitFor(() => expect(held.arrived()).toBe(true))
    const other = within(orders()).getAllByRole('tab', { name: /^文書/ })[0]!
    other.focus()
    await held.release()
    await waitFor(() => expect(picker()).not.toBeNull())
    expect(document.activeElement).toBe(other)
  })
  it('［選んだ欄を写す］→ 確かめの［やめる］→［選んだ欄を写す］', async () => {
    start([mine({ guidance: { text: '消える文' } }), earlier()])
    await openWriting()
    await openRef(/^前回の計画/)
    await waitFor(() => expect(copyCheck('指導の内容')).not.toBeNull())
    fireEvent.click(copyCheck('指導の内容')!)
    hit(/^選んだ欄を写す/, refPane())
    const stopButton = () => within(refPane()).queryByRole('button', { name: 'やめる' })
    await waitFor(() => expect(stopButton()).not.toBeNull())
    await focusOn(stopButton)
    hit('やめる', refPane())
    await focusOn(() => within(refPane()).queryByRole('button', { name: /^選んだ欄を写す/ }))
  })
  it('写せなかった：その知らせへ', async () => {
    const desk = start([mine(), earlier()])
    await openWriting()
    await openRef(/^前回の計画/)
    await waitFor(() => expect(copyCheck('指導の内容')).not.toBeNull())
    fireEvent.click(copyCheck('指導の内容')!)
    desk.answer(copyPost, () => json({ status: 400 }, 400))
    const b = hit(/^選んだ欄を写す/, refPane())
    await waitFor(() => expect(refPane().querySelector('[data-focus="copy-note"]')).not.toBeNull())
    await pause()
    // ボタンが残って押せるなら、そのままでよい。body には落とさない
    expect([b, refPane().querySelector('[data-focus="copy-note"]')]).toContain(document.activeElement)
  })
  it('［下書きを保存する］が 409：重なりの知らせへ。［保存されている内容と見比べる］：左のタブへ', async () => {
    const desk = start([mine()])
    await openWriting()
    await conflict(desk)
    await focusOn(notices)
    hit('保存されている内容と見比べる', sheet())
    await waitPage(ELSEWHERE)
    await pause()
    expect(document.activeElement).toBe(selectedTab())
    expect(squeeze(selectedTab().textContent)).toContain('保存されている内容')
  })
  it('保存の 409 を待つ間に欄へ移っていれば、奪わない', async () => {
    const desk = start([mine()])
    await openWriting()
    desk.savedElsewhere('doc-1')
    const held = desk.hold(savePut)
    change()
    hit('下書きを保存する')
    await waitFor(() => expect(held.arrived()).toBe(true))
    box('指導の内容').focus()
    await held.release()
    await waitFor(() => expect(within(sheet()).queryByRole('button', { name: '保存されている内容と見比べる' })).not.toBeNull())
    expect(document.activeElement).toBe(box('指導の内容'))
  })
  it('候補の［結果を開いて確かめる］：検査結果の画面の見出しへ', async () => {
    start([mine()], undefined, { ...doctorSession, permissions: [...doctorSession.permissions, 'record.history.read.view'] })
    await openWriting()
    await openRef(/^差し込む値/)
    await waitFor(() => expect(candidate('7.6')).not.toBeNull())
    hit(/^結果を開いて確かめる/, candidate('7.6')!)
    const heading = () => screen.queryByRole('heading', { name: /^検査結果/ })
    await waitFor(() => expect(heading()).not.toBeNull())
    await focusOn(heading)
    await pause()
    expect(document.activeElement).toBe(heading())
  })
  it('候補の読みの失敗の［読み直す］：左のタブへ。文書の一覧の［読み直す］：「文書」のタブへ', async () => {
    const desk = start([mine()], (d) => d.answer(listRead, server500))
    await openExam()
    await openDocTab()
    await waitFor(() => expect(within(docPane()).queryByRole('button', { name: '読み直す' })).not.toBeNull())
    hit('読み直す', docPane())
    await waitFor(() => expect(within(docPane()).queryByRole('button', { name: /^続きを書く/ })).not.toBeNull())
    expect(document.activeElement?.id).toBe('exam-tab-documents')
    desk.answer(candidatesRead, server500)
    press(/^続きを書く/, docPane())
    await waitFor(() => expect(sheet().querySelector('textarea')).not.toBeNull())
    await openRef(/^差し込む値/)
    await waitFor(() => expect(within(refPane()).queryByRole('button', { name: '読み直す' })).not.toBeNull())
    hit('読み直す', refPane())
    await waitFor(() => expect(candidate('58.4')).not.toBeNull())
    expect(document.activeElement).toBe(selectedTab())
  })
  it('差し込めたか分からない欄の［読み直す］：その欄へ。待つ間に別の欄へ移っていれば奪わない', async () => {
    for (const moved of [false, true]) {
      const desk = start([mine()])
      await openWriting()
      desk.lose(savePut)
      await insert('58.4')
      const again = () => within(row('体重')).queryByRole('button', { name: '読み直す' })
      await waitFor(() => expect(again()).not.toBeNull())
      const held = desk.hold(documentRead)
      hit('読み直す', row('体重'))
      await waitFor(() => expect(held.arrived()).toBe(true))
      if (moved) box('指導の内容').focus()
      await held.release()
      await waitFor(() => expect(box('体重').value).toBe('58.4'))
      await focusOn(() => (moved ? box('指導の内容') : box('体重')))
      // 動作確認 R1：届いたと分かったので「保存されたか分かりません」を残さない
      expect(page()).not.toContain('保存されたか分かりません')
      expect(page()).not.toContain('保存できていません')
      stop()
    }
  })
  it('前の値を読み足して［さらに前］が消えたら、その項目の見出しへ', async () => {
    const desk = start([mine()], (d) => { d.truncated = true })
    await openWriting()
    await openRef(/^差し込む値/)
    const more = await waitFor(() => {
      const b = within(refPane()).getAllByRole('button').find((x) => /前の値|さらに/.test(x.textContent ?? ''))
      expect(b).toBeTruthy()
      return b!
    })
    more.focus()
    fireEvent.click(more)
    await waitFor(() => expect(desk.of(candidatesRead).length).toBe(2))
    await pause()
    expect(document.activeElement).not.toBe(document.body)
    expect(refPane().contains(document.activeElement)).toBe(true)
  })
})

describe('HZ-104 U4 確定・破棄した文書を「下書き」と見せない（UI-4-1・UI-4-2）', () => {
  /** 文書の一覧（DO）へ移り、確定した文書が選ばれ、知らせにフォーカスがある（E2b で、診察画面から行き先を変えた。documents.md 28節）。 */
  const doneInList = async (text: RegExp) => {
    await waitFor(() => expect(screen.queryByRole('region', { name: 'この患者の文書' })).not.toBeNull())
    await waitFor(() => expect(squeeze(document.activeElement?.textContent)).toMatch(text))
    expect(document.activeElement?.getAttribute('data-focus')).toBe('notice')
    expect(screen.queryByRole('region', { name: '文書の欄' })).toBeNull()
  }
  it('窓を閉じた後に確定できたと分かった：文書の一覧へ移って知らせる', async () => {
    const desk = start([mine()])
    await openWriting()
    const held = desk.hold(finalizePost)
    press('確定する', await openFinalize())
    await waitFor(() => expect(held.arrived()).toBe(true))
    hit('閉じる', finalizeDialog()!)
    await focusOn(notices)
    await held.release()
    await doneInList(/療養計画書第1版を確定しました.*診察に戻る/)
    expect(document.activeElement).not.toBe(document.body)
  })
  it('結果が分からないまま閉じ、［確定されたか確かめる］で分かった：同じく移って知らせる', async () => {
    const desk = start([mine()])
    await openWriting()
    await unknownFinalize(desk, true)
    await focusOn(notices)
    hit('確定されたか確かめる', sheet())
    await doneInList(/療養計画書第1版を確定しました.*診察に戻る/)
  })
  it('ほかの窓が開いていて戻れない：札を「確定」にし、「下書き」も下書きの形も残さない', async () => {
    const desk = start([mine()])
    await openWriting()
    const draftShape = sheet().className
    const held = desk.hold(finalizePost)
    press('確定する', await openFinalize())
    await waitFor(() => expect(held.arrived()).toBe(true))
    hit('閉じる', finalizeDialog()!)
    const other = document.createElement('div') // 開く理由を選ぶ窓などの代わり
    other.setAttribute('role', 'dialog')
    document.body.append(other)
    try {
      await held.release()
      await waitFor(() => expect(heads()).toContain('確定'))
      expect(heads()).toContain('第1版')
      expect(heads()).not.toContain('下書き第1版')
      expect(sheet().className).not.toBe(draftShape)
      expect(squeeze(notices()?.textContent)).toContain('確定しました')
    } finally {
      other.remove()
    }
  })
  it('窓を閉じた後に破棄できたと分かった：同じく移って知らせる', async () => {
    const desk = start([mine()])
    await openWriting()
    const held = desk.hold(discardPost)
    press('下書きを破棄する')
    const dialog = await screen.findByRole('dialog')
    type(within(dialog).getByRole('textbox'), '架空の理由')
    fireEvent.click(within(dialog).getByRole('button', { name: /破棄する$/ }))
    await waitFor(() => expect(held.arrived()).toBe(true))
    hit('閉じる', dialog)
    await focusOn(notices)
    await held.release()
    await doneInList(/下書きを破棄しました/)
  })
  it.each([
    ['確定', (d: Desk) => d.finalizedElsewhere('doc-1'), '確定', '破棄第1版'],
    ['破棄', (d: Desk) => d.discardedElsewhere('doc-1'), '破棄', '確定第1版'],
  ] as const)('別の画面で%sされていた：札をその状態にし、「下書き」と出さない', async (_n, end, label, not) => {
    const desk = start([mine()])
    await openWriting()
    expect(heads()).toContain('下書き第1版')
    end(desk)
    change()
    fireEvent.click(saveButton())
    await waitFor(() => expect(heads()).toContain(label))
    expect(heads()).not.toContain('下書き第1版')
    expect(heads()).not.toContain(not)
    expect(box('行動の目標').value).toBe('架空の行動の文')
  })
})

describe('HZ-587 U5・動作確認 R2 手で直した値の候補に［差し込む］を出し、見出しは今の値の由来を書く（20.5）', () => {
  const head = (label: string) => squeeze(within(refPane()).getAllByRole('heading').find((h) => squeeze(h.textContent).includes(label))?.textContent)
  const insertButton = () => within(refPane()).queryByRole('button', { name: /^差し込む：体重 58\.4/ })
  it('差し込んだまま→直した→差し込み直した', async () => {
    const desk = start([mine()], likeServer)
    await openWriting()
    await insert('58.4')
    await waitFor(() => expect(box('体重').value).toBe('58.4'))
    expect(head('体重')).toContain(squeeze('今の値：58.4 kg（差し込み）'))
    expect(head('体重')).not.toContain('入れ替わります')
    expect(squeeze(refPane().textContent)).toContain('差し込み済み')
    expect(insertButton()).toBeNull()

    type(box('体重'), '58.0')
    await waitFor(() => expect(head('体重')).toContain(squeeze('今の値：58.0 kg（手で直した）。差し込むと入れ替わります')))
    expect(squeeze(refPane().textContent)).not.toContain('差し込み済み')
    expect(insertButton()).not.toBeNull()
    type(dateBox('体重')!, '2026/12/11')

    fireEvent.click(insertButton()!)
    await waitFor(() => expect(desk.find('doc-1').cells.weight).toEqual({ value: '58.4', valueDate: null, source: 'w-today' }))
    await waitFor(() => expect(box('体重').value).toBe('58.4'))
    expect(head('体重')).toContain(squeeze('今の値：58.4 kg（差し込み）'))
    expect(squeeze(row('体重').textContent)).toContain('差し込み：')
    expect(squeeze(row('体重').textContent)).not.toContain('手で直した')
  })
})

describe('U6 確定の窓の知らせ（見本 do-confirm.html）', () => {
  it('注意の形の中に、件数の文とチェックを置く。写したままの欄の一覧は注意の形に入れない', async () => {
    const desk = start([mine({ hba1c: { value: '7.4', valueDate: null, source: 'a-nov' }, guidance: { text: '前回の指導の文', copiedFrom: 'doc-aug-v1' } }), earlier('doc-aug', { number: 2 })], (d) => {
      d.sources.find((s) => s.sourceId === 'a-nov')!.blocked = 'rj-1'
    })
    await openWriting()
    const dialog = await openFinalize()
    const checks = within(dialog).getAllByRole('checkbox')
    expect(checks.length).toBe(desk.notices(desk.find('doc-1')).length)
    expect(checks.length).toBe(2)
    const group = within(dialog).getByRole('group', { name: '次の知らせを確かめてください（2件）。' })
    const notice = group.closest('[data-kind="warning"]')
    expect(notice).not.toBeNull()
    for (const c of checks) expect(notice!.contains(c)).toBe(true)
    expect(squeeze(notice!.textContent)).not.toContain('写したままの欄')
  })
})

describe('Q1 破棄した文書を、状態のない行として残さない（20.3・26.0・27節の12）', () => {
  it('破棄した文書だけなら「この受付の文書はありません。」。ほかの文書の行は残る', async () => {
    const desk = start([mine({}, { status: 'discarded' })])
    await openExam()
    await openDocTab()
    await waitFor(() => expect(within(docPane()).queryByText('この受付の文書はありません。')).not.toBeNull())
    stop()
    start([mine({}, { status: 'discarded' }), plan('doc-2', { status: 'finalized', finalizedAt: '2026-12-12T01:18:00Z' }), plan('doc-3', { status: 'cancelled', finalizedAt: '2026-12-12T01:16:00Z' })])
    await openExam()
    await openDocTab()
    await waitFor(() => expect(within(docPane()).queryAllByText('療養計画書').length).toBe(2))
    expect(squeeze(docPane().textContent)).toContain('確定第1版')
    expect(squeeze(docPane().textContent)).not.toContain('この受付の文書はありません')
    expect(desk.docs.length).toBe(1)
  })
  it('書く画面で破棄した後：知らせを出し、その行は残らない', async () => {
    start([mine()])
    await openWriting()
    press('下書きを破棄する')
    const dialog = await screen.findByRole('dialog')
    type(within(dialog).getByRole('textbox'), '架空の理由')
    fireEvent.click(within(dialog).getByRole('button', { name: /破棄する$/ }))
    const list = await screen.findByRole('region', { name: 'この患者の文書' })
    await waitFor(() => expect(squeeze(document.activeElement?.textContent)).toMatch(/下書きを破棄しました.*診察に戻る/))
    await waitFor(() => expect(within(list).queryByText('この患者の文書はありません。')).not.toBeNull())
    // 診察に戻っても、破棄した下書きの行は残らない
    press('診察に戻る')
    await waitFor(() => expect(within(docPane()).queryByText('この受付の文書はありません。')).not.toBeNull())
    await act(async () => undefined)
  })
})

describe('HZ-110 Q2 送れる入力が残っているのに、保存も始まらず失敗の知らせもない、という間を作らない（20.5・27節の18）', () => {
  const goalText = (desk: Desk) => desk.find('doc-1').cells.behavior_goal?.text ?? ''
  const rereadButton = () => within(row('体重')).queryByRole('button', { name: '読み直す' })
  /** 何も打たず、どこも押さずに待つ。3秒の自動の保存で文がサーバーに残り、同じ保存を繰り返さない。 */
  const savedByItself = async (desk: Desk, text: string) => {
    expect(goalText(desk), '待つ前から保存されていて、確かめになっていない').not.toBe(text)
    await waitFor(() => expect(goalText(desk)).toBe(text), { timeout: 12000 })
    await waitFor(() => expect(heads()).toContain('保存しました'))
    const sent = desk.of(savePut).length
    await pause(3300)
    expect(desk.of(savePut)).toHaveLength(sent)
    expect(page()).not.toContain('保存していない入力があります')
  }
  const arrivals = [['届いていた', true], ['届いていなかった', false]] as const

  it.each(arrivals)('差し込みの応答がなく（%s）、その間に書いた文の自動の保存も失敗した：［読み直す］の後、何も打たなくても保存する', async (_n, arrived) => {
    const desk = start([mine()])
    await openWriting()
    desk.lose(savePut, arrived)
    await insert('58.4')
    await waitFor(() => expect(rereadButton()).not.toBeNull())
    desk.answer(documentRead, server500)
    const reads = desk.of(documentRead).length
    change('途切れている間に書いた文')
    await waitFor(() => expect(desk.of(documentRead).length).toBe(reads + 1), { timeout: 12000 }) // 自動の保存は、先に読み直して決めようとして失敗する
    await waitFor(() => expect(heads()).toContain('保存できていません'))
    hit('読み直す', row('体重'))
    await waitFor(() => expect(rereadButton()).toBeNull())
    expect(box('体重').value).toBe(arrived ? '58.4' : '')
    expect(page()).not.toContain('保存されたか分かりません')
    expect(box('行動の目標').value).toBe('途切れている間に書いた文')
    await savedByItself(desk, '途切れている間に書いた文')
  })
  it('書いてすぐ差し込んだ保存が届かなかった：［読み直す］の後、何も打たなくても保存する', async () => {
    const desk = start([mine()])
    await openWriting()
    change('差し込む直前に書いた文')
    desk.lose(savePut, false)
    await insert('58.4')
    await waitFor(() => expect(rereadButton()).not.toBeNull())
    hit('読み直す', row('体重'))
    await waitPage('差し込みは保存されていませんでした。')
    await savedByItself(desk, '差し込む直前に書いた文')
  })
  it('［読み直す］も失敗した：直前に書いた文は、何も打たなくても保存する', async () => {
    const desk = start([mine()])
    await openWriting()
    desk.answer(documentRead, server500)
    await insert('58.4') // 保存は届き、その後の読み直しだけが失敗
    await waitFor(() => expect(rereadButton()).not.toBeNull())
    change('読み直す直前に書いた文')
    desk.answer(documentRead, server500)
    hit('読み直す', row('体重'))
    await savedByItself(desk, '読み直す直前に書いた文')
  })
  it('写しが断られ、待っていた差し込みを送らなかった：待つ間に書いた文は、何も打たなくても保存する', async () => {
    const desk = start([mine(), earlier()])
    await openWriting()
    await openRef(/^前回の計画/)
    await waitFor(() => expect(copyCheck('指導の内容')).not.toBeNull())
    fireEvent.click(copyCheck('指導の内容')!)
    const held = desk.hold(copyPost, false)
    hit(/^選んだ欄を写す/, refPane())
    await waitFor(() => expect(held.arrived()).toBe(true))
    change('写しを待つ間に書いた文')
    await insert('58.4')
    await held.answer(json({ status: 400 }, 400))
    await waitPage('差し込めませんでした。前の保存が済んでいません。')
    expect(desk.of(savePut)).toHaveLength(0)
    await savedByItself(desk, '写しを待つ間に書いた文')
  })
  it('破棄が断られた：直前に書いた文は、窓を閉じた後に何も打たなくても保存する', async () => {
    const desk = start([mine()])
    await openWriting()
    change('破棄をやめて残す文')
    desk.answer(discardPost, () => json({ status: 400 }, 400))
    press('下書きを破棄する')
    const dialog = await screen.findByRole('dialog')
    type(within(dialog).getByRole('textbox'), '架空の理由')
    fireEvent.click(within(dialog).getByRole('button', { name: /破棄する$/ }))
    await waitPage('破棄できませんでした。')
    hit(/^(やめる|閉じる)$/, dialog)
    await savedByItself(desk, '破棄をやめて残す文')
  })
})
