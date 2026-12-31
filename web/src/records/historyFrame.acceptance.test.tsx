// #1415 の PR B（過去の記録 H を器と共通部品に載せ替える。リスクA）の受入テスト（画面の試験）。実装より先に、実装者とは別に qa が書いた。架空の患者・職員だけを使う。
// 照らしたもの：#1415 の受入条件1〜3・11・12・14と【画面の設計】の3・5・6節。見える位置・送っても残るか・すき間（受入条件1・11〜13）は jsdom では測れないので、
// 通し試験 web/e2e/history-frame.e2e.ts で確かめる。検査結果・結果への対応（PR A）はここに書かない。
// 新しい部品の名前は推測しない。状態の札だけは、設計が名指しした共通部品 StateLabel の印（data-state）で見る。
// 「下書き」「訂正あり」などの後ろの説明（職員・日時・理由・第N版）を札の中に入れるか外に出すかは、設計が決めていないので、どちらでも通る。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as addenda from './addendumTestkit.test'
import { HistoryScreen } from './HistoryScreen'
import * as app from './recordPrintKit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

type Json = Record<string, unknown>
const { json, problem, p1, p2, num7, settle } = app
const flat = (el: Element | null) => (el?.textContent ?? '').replace(/\s+/g, '')
const main = () => screen.getByRole('main')
/** a が b より前にある（見出し → 今の条件 → 知らせ → 区画の順を見る）。 */
const isBefore = (a: Element, b: Element) => (a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING) !== 0
const NONE = 'なし（すべての記録）'
const isHistory = (url: string) => url.startsWith('/api/record-history/')

/** 見出し（h1）と今の条件の行が1つずつあり、帯2と同じ患者のもので、もう一方の患者の患者IDは本体にない。 */
function expectHead(who: app.Person, condition: string, when = ''): { heading: HTMLElement; line: HTMLElement } {
  const all = within(main()).queryAllByRole('heading', { level: 1 })
  expect(all, `${when}：h1 が1つでない`).toHaveLength(1)
  expect(flat(all[0]!), `${when}：見出し`).toBe(flat2(`過去の記録：${who.name}（患者ID ${num7(who)}）`))
  expect(app.banner().textContent, `${when}：帯2の患者`).toContain(num7(who))
  expect(flat(main()), `${when}：別の患者の患者IDが本体に出ている`).not.toContain(num7(who === p1 ? p2 : p1))
  const line = within(main()).queryAllByText(/^一覧の絞り込み：/)
  expect(line.map(flat), `${when}：今の条件の行`).toEqual([flat2(`一覧の絞り込み：${condition}`)])
  return { heading: all[0]!, line: line[0]! }
}
const flat2 = (t: string) => t.replace(/\s+/g, '')

type Answer = Response | Promise<Response> | undefined
/** 過去の記録の読みだけに割り込む（undefined なら台帳どおり）。start の後に呼ぶ。 */
function interceptHistory(server: app.Server, on: (patientId: string, search: string, ordinary: () => Promise<Response>) => Answer): void {
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = new URL(String(input), 'http://localhost')
    const ordinary = () => server.fetch(input, init)
    return (isHistory(url.pathname) ? await on(url.pathname.split('/').at(-1)!, url.search, ordinary) : undefined) ?? (await ordinary())
  }))
}
async function goHistory(who: app.Person): Promise<void> {
  await app.openPatient(who)
  fireEvent.click(app.nav().getByRole('button', { name: /過去の記録/ }))
  await waitFor(() => expect(within(main()).queryByRole('heading', { level: 1, name: /^過去の記録：/ })).not.toBeNull())
}
const form = () => within(main()).getByRole('form', { name: '記録の絞り込み' })
const press = (scope: HTMLElement, name: string) => {
  const button = within(scope).getByRole('button', { name })
  button.focus()
  fireEvent.click(button)
}

// ======================================================================

describe('#1415 受入条件1・3・11（過去の記録。jsdom では並びの順だけ）・UI-6-10：どの状態でも、見出し・今の条件の行・知らせが、送る区画（絞り込みの欄と一覧）より上に同じ形で出る', () => {
  const failed = '過去の記録を読み込めませんでした'
  const cases: { state: string; answer: () => Response | Promise<Response>; text: string; retry: number }[] = [
    { state: '読み込み中', answer: () => new Promise<Response>(() => undefined), text: '過去の記録を読み込んでいます…', retry: 0 },
    { state: '記録がない（空）', answer: () => json({ patientId: 'p-2', truncated: false, otherDrafts: [], otherItems: [], omittedItemTypes: [], records: [] }), text: 'この患者の確定した記録はありません（取消した記録を除く）。', retry: 0 },
    { state: '読めない（500）', answer: () => problem(500, 'internal'), text: failed, retry: 1 },
    { state: '読めない（通信が切れた）', answer: () => Promise.reject<Response>(new TypeError('Failed to fetch')), text: failed, retry: 1 },
    { state: '読む権限がない（403）', answer: () => problem(403, 'forbidden'), text: '', retry: 1 },
    { state: '患者が見つからない（404）', answer: () => problem(404, 'not-found'), text: 'この患者の記録を開けませんでした。患者を探し直してください。', retry: 1 },
    { state: '応答が別の患者のもの', answer: () => json({ patientId: 'p-1', truncated: false, otherDrafts: [], otherItems: [], omittedItemTypes: [], records: [] }), text: '開いている患者と違う記録が返ったため、表示しません。患者を開き直してください。', retry: 1 },
  ]
  it.each(cases)('$state', async ({ answer, text, retry }) => {
    const server = app.start([app.record('r-1'), app.record('r-2', { patient: p2 })])
    interceptHistory(server, (id) => (id === 'p-2' ? answer() : undefined))
    await goHistory(p2)
    if (text !== '') await within(main()).findByText(new RegExp(`^${text}`))
    await waitFor(() => expect(within(main()).queryAllByRole('button', { name: 'もう一度読み込む' })).toHaveLength(retry))
    await settle()
    const { heading, line } = expectHead(p2, NONE)
    expect(isBefore(heading, line), '見出しが、今の条件の行より上にない').toBe(true)
    expect(isBefore(line, form()), '今の条件の行が、絞り込みの欄（一覧と一緒に送る）より上にない').toBe(true)
    if (retry === 1 && text !== '') expect(isBefore(line, within(main()).getByText(new RegExp(`^${text}`))), '知らせが、今の条件の行より上にある').toBe(true)
    expect(document.querySelectorAll('[data-record-id]'), '読めていないのに記録が出ている').toHaveLength(0)
  })

  it('読めたとき：条件を当てた後も、見出し → 今の条件の行 → 絞り込みの欄 → 一覧の順。欄だけを変えた・期間が逆のときの知らせは、送る区画（欄）より上に出て、今の条件の行は一覧に当てている条件のまま', async () => {
    app.start([app.record('r-1')])
    await goHistory(p1)
    const list = () => screen.findByRole('list', { name: /診療の日時の新しい順/ })
    await list()
    fireEvent.change(within(form()).getByLabelText('職種'), { target: { value: 'physician' } })
    press(form(), '絞り込む')
    await list()
    await settle()
    const inOrder = async (condition: string, notices: Element[] = []) => {
      const { heading, line } = expectHead(p1, condition)
      const order = [heading, line, ...notices, form(), await list()]
      for (let i = 1; i < order.length; i++) expect(isBefore(order[i - 1]!, order[i]!), `${flat(order[i - 1]!).slice(0, 20)} が ${flat(order[i]!).slice(0, 20)} より上にない`).toBe(true)
    }
    await inOrder('職種 医師')
    fireEvent.change(within(form()).getByLabelText('診療の日（から）'), { target: { value: '2026/12/10' } })
    fireEvent.change(within(form()).getByLabelText('診療の日（まで）'), { target: { value: '2026/12/01' } })
    press(form(), '絞り込む')
    await inOrder('職種 医師', [screen.getByText(/まだ一覧に当てていません/)])
    await inOrder('職種 医師', [screen.getByText(/期間の終わりは、始まりと同じかそれより後の日に/)])
    press(form(), '絞り込みをやめる')
    await list()
    await settle()
    await inOrder(NONE)
    expect(document.activeElement, '［絞り込みをやめる］の後のフォーカス').toBe(within(form()).getByRole('button', { name: '絞り込みをやめる' }))
  })

  it('受入条件2・UI-7-6：読めずに［もう一度読み込む］を押し、また失敗し、もう一度押して読めても、見出しと今の条件の行が残り、フォーカスがページの外（body）に落ちない', async () => {
    const server = app.start([app.record('r-1')])
    let broken = true
    interceptHistory(server, () => (broken ? problem(500, 'internal') : undefined))
    await goHistory(p1)
    for (const when of ['また失敗した後', '読めた後']) {
      await within(main()).findByText(/^過去の記録を読み込めませんでした/)
      broken = when === 'また失敗した後'
      press(main(), 'もう一度読み込む')
      if (!broken) await screen.findByRole('list', { name: /診療の日時の新しい順/ })
      await settle()
      expectHead(p1, NONE, when)
      expect(document.activeElement, when).not.toBe(document.body)
    }
  })
})

describe('#1415 受入条件12・UI-4-1：記録の状態が、色や形だけでなく文字の札（StateLabel）で出る', () => {
  const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
  const other = { staffId: 'd-2', displayName: '架空 二郎' }
  const visit = { encounterId: 'enc-1', serviceDate: '2026-11-14', acceptedAt: '2026-11-14T00:12:00Z', clinicalAt: '2026-11-14T00:12:00Z', department: { id: 'dep-1', code: '01', name: '内科' } }
  const base = { patientId: 'p-1', versionId: 'v-1', versionNumber: 1, encounterId: 'enc-1', profession: 'physician', status: 'finalized', author: doctor, clinicalAt: visit.clinicalAt, finalizedAt: '2026-11-14T01:40:00Z', finalizedBy: doctor }
  const voiding = { voidedBy: other, voidedAt: '2026-11-15T02:00:00Z', reason: '架空の理由の文' }
  const cancelled = { status: 'cancelled', cancellation: { cancelledBy: other, cancelledAt: '2026-11-15T02:00:00Z', cause: 'mixup', reason: '架空の理由の文' } }
  const draft = { status: 'draft', versionId: null, finalizedAt: null, finalizedBy: null }
  const soap = (over: Json = {}): Json => ({ ...base, recordId: 'x', recordType: 'physician_soap', subjective: '架空の訴え', objective: '', assessment: '', plan: '', voiding: null, rewriteOf: null, ...over })
  const nutrition = (over: Json = {}): Json => ({ ...soap(), recordType: 'nutrition_guidance', profession: 'dietitian', guidanceMinutes: 30, guidanceForm: 'individual', nutritionRequest: null, readStateForViewer: null, ...over })
  const rx = (over: Json = {}): Json => ({
    ...base, ...visit, prescriptionId: 'x', recordType: 'prescription', correctionReason: null, correctionInProgress: null, cancellation: null, dispensing: 'outside',
    lines: [{ lineNo: 1, drugReleaseId: 'rel-1', drugCode: 'ZX0001', drugName: '架空薬A錠', drugSource: null, drugVersion: null, dose: { mode: 'uniform', amount: '1.5', unit: 'tablet', per: 'once', substance: 'product' }, unitLabel: '錠', usageReleaseId: 'rel-2', usageCode: 'tid', usageName: '1日3回毎食後', duration: { kind: 'days', value: '14' }, note: '' }],
    ...over,
  })
  const lab = (over: Json = {}): Json => ({ ...base, ...visit, labOrderId: 'x', recordType: 'lab-order', orderedOn: '2026-11-14', timing: 'next_visit', scheduledOn: null, destination: 'outside', items: [{ itemNo: 1, code: 'ZL0001', name: 'HbA1c', specimen: 'blood' }], cancellation: null, ...over })
  const request = (over: Json = {}): Json => ({ ...base, ...visit, nutritionRequestId: 'x', recordType: 'nutrition-request', orderedOn: '2026-11-14', purpose: '架空の目的', requestedGuidance: '', cautions: '', cancellation: null, ...over })

  const who = ['架空二郎', '2026/11/1511:00']
  const cases: { name: string; records?: Json[]; items?: Json[]; state: string; text: RegExp; also: string[] }[] = [
    { name: '医師の記録・確定', records: [soap()], state: 'confirmed', text: /^確定/, also: ['架空一郎'] },
    { name: '医師の記録・訂正あり', records: [soap({ versionNumber: 2 })], state: 'corrected', text: /^訂正あり/, also: ['第2版'] },
    { name: '医師の記録・取消', records: [soap({ voiding })], state: 'voided', text: /^取消/, also: [...who, '架空の理由の文'] },
    { name: '医師の記録・訂正の後に取消', records: [soap({ versionNumber: 2, voiding })], state: 'voided', text: /^取消/, also: [...who, '架空の理由の文'] },
    { name: '医師の記録・下書き', records: [soap(draft)], state: 'draft', text: /^下書き/, also: ['あなたの下書き・未確定'] },
    { name: '医師の記録・訂正の下書き', records: [soap({ ...draft, versionNumber: 2 })], state: 'draft', text: /^訂正の下書き/, also: ['第2版', '未確定'] },
    { name: '栄養指導の記録・確定', records: [nutrition()], state: 'confirmed', text: /^確定/, also: [] },
    { name: '栄養指導の記録・訂正あり', records: [nutrition({ versionNumber: 2 })], state: 'corrected', text: /^訂正あり/, also: ['第2版'] },
    { name: '栄養指導の記録・取消', records: [nutrition({ voiding })], state: 'voided', text: /^取消/, also: [...who, '架空の理由の文'] },
    { name: '栄養指導の記録・下書き', records: [nutrition(draft)], state: 'draft', text: /^下書き/, also: ['未確定'] },
    { name: '栄養指導の記録・訂正の下書き', records: [nutrition({ ...draft, versionNumber: 2 })], state: 'draft', text: /^訂正の下書き/, also: ['第2版', '未確定'] },
    { name: '処方・確定', items: [rx()], state: 'confirmed', text: /^確定/, also: ['架空一郎'] },
    { name: '処方・訂正あり', items: [rx({ versionNumber: 2 })], state: 'corrected', text: /^訂正あり/, also: ['第2版'] },
    { name: '処方・取消', items: [rx(cancelled)], state: 'voided', text: /^取消/, also: [...who, '架空の理由の文'] },
    { name: '検査の指示・確定', items: [lab()], state: 'confirmed', text: /^確定/, also: ['架空一郎', '2026/11/1410:40'] },
    { name: '検査の指示・取消', items: [lab(cancelled)], state: 'voided', text: /^取消/, also: who },
    { name: '栄養指導の依頼・確定', items: [request()], state: 'confirmed', text: /^確定/, also: ['架空一郎', '2026/11/1410:40'] },
    { name: '栄養指導の依頼・取消', items: [request(cancelled)], state: 'voided', text: /^取消/, also: who },
  ]
  it.each(cases)('$name：その状態の札が1つだけあり、ほかの状態の札はない。誰が・いつ・なぜ・第何版は、これまでどおり行の中で読める', async ({ records = [], items = [], state, text, also }) => {
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => (isHistory(String(input)) ? json({ patientId: 'p-1', truncated: false, otherDrafts: [], omittedItemTypes: [], records, otherItems: items }) : new Response('', { status: 404 }))))
    render(<HistoryScreen patient={addenda.patient} accessReason={null} />)
    const [article, ...rest] = within(await screen.findByRole('list', { name: /診療の日時の新しい順/ })).getAllByRole('article')
    expect(rest).toHaveLength(0)
    const labels = [...article!.querySelectorAll<HTMLElement>('[data-state]')]
    expect(labels.map((l) => l.dataset.state), '行の状態の札').toEqual([state])
    expect(labels[0]!.textContent).toMatch(text)
    for (const words of also) expect(flat(article!)).toContain(words)
  })

  it('未読の栄養指導の記録（依頼した医師）：確定の札と「未読」の札が別々に出る（1つにまとめない）', async () => {
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL) => (isHistory(String(input)) ? json({ patientId: 'p-1', truncated: false, otherDrafts: [], omittedItemTypes: [], otherItems: [], records: [nutrition({ readStateForViewer: 'unread' })] }) : new Response('', { status: 404 }))))
    render(<HistoryScreen patient={addenda.patient} accessReason={null} />)
    const article = within(await screen.findByRole('list', { name: /診療の日時の新しい順/ })).getByRole('article')
    expect([...article.querySelectorAll<HTMLElement>('[data-state]')].map((l) => [l.dataset.state, l.textContent])).toEqual([['confirmed', expect.stringMatching(/^確定/)], ['unconfirmed', '未読']])
  })
})

describe('#1415 受入条件14（別の記録の追記の操作・読み直しの失敗・絞り込みの欄・遅れた印刷の知らせだけ）：知らせが一覧の上や中に出ても消えても、書きかけの追記の欄が作り直されず、入力とカーソルの位置が残る', () => {
  const { addendum, button, correcting, dialog, draftCard, field, must, newDraft, original, originalCard, type } = addenda
  const typed = '保存していない電話の内容'
  /** 書きかけの欄に打ち、カーソルを途中に置く。返す関数は、同じ欄が、そのまま残っているかを見る。 */
  function write(): (when: string, focused?: boolean) => void {
    const el = field('a-9', 'S')
    el.focus()
    type(el, typed)
    el.setSelectionRange(3, 5)
    return (when, focused = false) => {
      const now = field('a-9', 'S')
      expect(now, `${when}：書きかけの欄が作り直された`).toBe(el)
      expect(now.isConnected).toBe(true)
      expect(now.value, `${when}：入力`).toBe(typed)
      expect([now.selectionStart, now.selectionEnd], `${when}：カーソルの位置`).toEqual([3, 5])
      if (focused) expect(document.activeElement, `${when}：フォーカス`).toBe(el)
    }
  }
  const scene = (upper: addenda.Addendum[]): addenda.World => ({
    originals: [original('r-2', 'e-2', '2026-12-04T01:00:00Z', '新しい受付の訴え', { addenda: upper }), original('r-1', 'e-1', '2026-11-20T01:00:00Z', '古い受付の訴え', { addenda: [newDraft('a-9', { subjective: '保存した内容' })] })],
  })
  const draft = (id: string) => must(draftCard(id), `追記 ${id} の下書き`)
  const upper = () => originalCard('r-2')

  const operations: [string, addenda.Addendum[], () => Promise<void>, string][] = [
    ['追記の確定', [newDraft('a-2', { subjective: '別の追記' })], async () => {
      await addenda.press(button(draft('a-2'), '確定へ進む'))
      await addenda.press(button(await dialog('追記を確定する'), '確定する'))
    }, '追記を確定しました。'],
    ['追記の訂正の確定', [correcting(addendum('a-2', { objective: '別の所見' }), { reason: '架空の理由' })], async () => {
      await addenda.press(button(draft('a-2'), '内容を確かめて訂正を確定する'))
      await addenda.press(button(await dialog('追記の訂正を確定する'), '訂正を確定する'))
    }, '訂正'],
    ['追記の取消', [addendum('a-2', { objective: '別の所見' })], async () => {
      await addenda.press(button(upper(), 'この追記を取消にする'))
      const d = await dialog('追記を取消にする')
      type(within(d).getByLabelText(/取消の理由/), '架空の理由')
      await addenda.press(button(d, '取消にする'))
    }, '取消'],
    ['追記の書き始め', [], () => addenda.press(button(upper(), '追記する')), ''],
  ]
  it.each(operations)('別の記録の「%s」：一覧の読み直しを待つ間と、読み直されて知らせが出た後', async (name, extra, operate, notice) => {
    const { server } = await addenda.openHistory(scene(extra))
    const same = write()
    // すぐ届く応答だと、読み直しの途中の画面が描かれないまま終わるので、読み直しを止めておく
    let release: () => void = () => undefined
    const gate = new Promise<void>((resolve) => (release = resolve))
    server.intercept = async (c) => {
      if (isHistory(c.url)) await gate
      return undefined
    }
    const reads = server.reads()
    await operate()
    addenda.noDialog()
    expect(server.reads()).toBeGreaterThan(reads)
    expect(document.body.textContent).toContain('過去の記録を読み直しています…')
    same(`${name}：読み直しを待つ間`)
    release()
    await waitFor(() => expect(document.body.textContent).not.toContain('過去の記録を読み直しています…'))
    await addenda.settle()
    if (notice !== '') await waitFor(() => expect(upper().querySelector('.addenda-notice')?.textContent ?? '').toContain(notice))
    same(`${name}の後`)
  })

  it('読み直しに失敗した知らせが一覧の上に出た後と、［もう一度読み直す］で消えた後', async () => {
    const { server } = await addenda.openHistory(scene([]))
    const same = write()
    server.intercept = (c) => (isHistory(c.url) ? addenda.json({}, 500) : undefined)
    await addenda.press(button(upper(), '追記する'))
    await waitFor(() => expect(document.body.textContent).toContain('過去の記録を読み直せませんでした。'))
    same('失敗の知らせが出た後')
    server.intercept = null
    await addenda.press(button(document.body, 'もう一度読み直す'))
    expect(document.body.textContent).not.toContain('過去の記録を読み直せませんでした。')
    same('失敗の知らせが消えた後')
  })

  it('絞り込みの欄を変えた知らせ・期間が逆の知らせが出た後と、欄を戻して消えた後', async () => {
    await addenda.openHistory(scene([]))
    const same = write()
    const [from, to] = [screen.getByLabelText('診療の日（から）'), screen.getByLabelText('診療の日（まで）')]
    type(from, '2026/12/10')
    type(to, '2026/12/01')
    expect(document.body.textContent).toContain('まだ一覧に当てていません')
    same('欄を変えた知らせが出た後')
    await addenda.press(button(document.body, '絞り込む'))
    expect(document.body.textContent).toContain('期間の終わりは、始まりと同じかそれより後の日にしてください。')
    same('期間が逆の知らせが出た後')
    type(from, '')
    type(to, '')
    await addenda.press(button(document.body, '絞り込む'))
    expect(document.body.textContent).not.toMatch(/まだ一覧に当てていません|期間の終わりは/)
    same('知らせが消えた後')
  })

  it('受入条件13：打っている途中で、記録の版の印刷の遅れた知らせが届いても、フォーカスも欄に残る。［この知らせを閉じる］の後も、入力とカーソルの位置が残る', async () => {
    const server = app.start([app.record('r-1'), app.record('a-9', { recordType: 'physician_addendum', of: 'r-1', draft: true, versions: [app.version('保存した')] })])
    const print = app.held()
    server.prints = [print.reply]
    await app.openHistory(p1)
    app.run(await app.openPrint('r-1', 1))
    await waitFor(() => expect(print.waiting()).toBe(1))
    await app.closeDialog()
    const same = write()
    await print.release(server.created('/api/records/r-1/versions/r-1-v1/prints'))
    const text = /印刷の窓を閉じたため、記録の版の印刷の結果を画面に出しませんでした。/
    await screen.findByText(text)
    same('知らせが届いた後', true)
    press(main(), 'この知らせを閉じる')
    await settle()
    expect(screen.queryByText(text)).toBeNull()
    same('知らせを閉じた後')
    expect(document.activeElement, '知らせを閉じた後のフォーカス').not.toBe(document.body)
  })
})

describe('#1415 受入条件1・HZ-006・HZ-007・HZ-010（見出しの患者・今の条件の行と、一覧の中身の患者・条件だけ）：操作の順番を入れ替えても、見出し・条件の行と違う患者・条件の記録が並ばない（design-and-verification.md 3.5。種を固定）', () => {
  /** 種を固定した乱数（mulberry32）。 */
  function random(seed: number) {
    let a = seed
    return (n: number) => {
      a = (a + 0x6d2b79f5) | 0
      let t = Math.imul(a ^ (a >>> 15), 1 | a)
      t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
      return Math.floor((((t ^ (t >>> 14)) >>> 0) / 4294967296) * n)
    }
  }
  const operations = ['P1の過去の記録を開く', 'P2の過去の記録を開く', '職種を切り替えて絞り込む', '取消を表示を切り替えて絞り込む', '絞り込みをやめる', '基本情報へ移って戻る'] as const
  const replies = ['すぐ読める', '失敗する', '次の操作の後に届く'] as const

  it.each([1415, 14153, 14154])('種 %i：同じ読みの P1・P2 を開き替え、絞り込みを変え、別の画面へ移って戻る。読みは、すぐ読める・失敗する・次の操作の後に遅れて届くを混ぜる', async (seed) => {
    const next = random(seed)
    const done: string[] = []
    const counts = new Map<string, number>()
    const count = (key: string) => counts.set(key, (counts.get(key) ?? 0) + 1)
    let late: (() => void)[] = []
    let shown = 0
    /** いま出ているべき一覧の読み（いちばん後に頼んだもの）。answered：応答が届いた。 */
    let latest = { answered: false }
    let reply: (typeof replies)[number] = 'すぐ読める'
    const server = app.start([app.record('r-1'), app.record('r-2', { patient: p2 })])
    /** 記録の中身に、どの患者の・どの条件の読みへの答えかを書く。 */
    const mark = (id: string, prof: boolean, voided: boolean) => `〔${id}／${prof ? '医師' : '全職種'}／${voided ? '取消も' : '取消なし'}〕`
    interceptHistory(server, (id, search, ordinary) => {
      count(reply)
      const read = { answered: reply === 'すぐ読める' }
      latest = read
      if (reply === '失敗する') return problem(500, 'internal')
      const q = new URLSearchParams(search)
      const answer = ordinary().then(async (r) => {
        const body = (await r.json()) as { records: Json[] }
        return json({ ...body, records: body.records.map((x) => ({ ...x, subjective: mark(id, q.get('profession') === 'physician', q.get('includeVoided') === 'true') })) })
      })
      if (reply === 'すぐ読める') return answer
      return new Promise<Response>((resolve) => late.push(() => {
        read.answered = true
        resolve(answer)
      }))
    })
    let who = p1
    let [prof, voided] = [false, false]
    const check = (when: string) => {
      const condition = [prof ? '職種 医師' : '', voided ? '取消を含む' : ''].filter((x) => x !== '').join('、')
      expectHead(who, condition === '' ? NONE : condition, when)
      const marks = flat(main()).match(/〔[^〕]*〕/g) ?? []
      if (marks.length > 0) shown++
      // 後から届いた前の読みに追い越されて、読めた一覧が消えたままにならない
      if (latest.answered) expect(marks.length, `${when}：読めたのに一覧が出ていない`).toBeGreaterThan(0)
      for (const m of marks) expect(m, `${when}：一覧の記録の患者と条件`).toBe(mark(who.patientId, prof, voided))
      for (const row of main().querySelectorAll('[data-patient-id]')) expect(row.getAttribute('data-patient-id'), `${when}：行の患者`).toBe(who.patientId)
    }
    try {
      for (let i = 0; i < 30; i++) {
        const op = operations[i === 0 ? next(2) : next(operations.length)]!
        reply = replies[next(replies.length)]!
        done.push(`${op}（${reply}）`)
        const before = late
        late = []
        if (op === 'P1の過去の記録を開く' || op === 'P2の過去の記録を開く') {
          who = op === 'P1の過去の記録を開く' ? p1 : p2
          ;[prof, voided] = [false, false]
          await goHistory(who)
        } else if (op === '基本情報へ移って戻る') {
          fireEvent.click(app.nav().getByRole('button', { name: '基本情報' }))
          await screen.findByRole('heading', { level: 1, name: /^基本情報：/ })
          ;[prof, voided] = [false, false]
          fireEvent.click(app.nav().getByRole('button', { name: /過去の記録/ }))
        } else if (op === '絞り込みをやめる') {
          ;[prof, voided] = [false, false]
          press(form(), '絞り込みをやめる')
        } else {
          if (op === '職種を切り替えて絞り込む') {
            prof = !prof
            fireEvent.change(within(form()).getByLabelText('職種'), { target: { value: prof ? 'physician' : '' } })
          } else {
            voided = !voided
            fireEvent.click(within(form()).getByRole('checkbox', { name: '取消を表示' }))
          }
          press(form(), '絞り込む')
        }
        count(op)
        await settle()
        check(`${i + 1}回目の直後`)
        // 前の操作で頼んだ読みが、今ごろ届く
        await act(async () => {
          for (const release of before) release()
          await new Promise((r) => setTimeout(r, 20))
        })
        check(`${i + 1}回目の後に、前の読みが届いた後`)
      }
      // 選ばれなかった操作・遅れなかった応答・一度も出なかった一覧があれば、確かめたことにならない
      for (const key of [...operations, ...replies]) expect(counts.get(key) ?? 0, `「${key}」が一度も起きていない`).toBeGreaterThan(0)
      expect(shown, '一覧が一度も出ていない').toBeGreaterThan(5)
    } catch (e) {
      throw new Error(`種 ${seed}、操作の列：${done.join(' → ')}`, { cause: e })
    }
  })
})
