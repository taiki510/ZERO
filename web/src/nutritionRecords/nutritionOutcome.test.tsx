// 栄養指導の画面の、断られた・結果が分からないときの書き分けと、読み直しを待つ間の欄、依頼の段、前の版の札（#1126。docs/specs/nutrition-records.md 15.2・15.4・15.9・15.11）。
// PR #1160 のレビューの必須の指摘を直したときに、開発担当が足した。画面の部品と偽の API は testkit.test.tsx。架空の患者だけを使う。
// 偽の 409 の符号は、サーバーのコード（RecordsEndpoints.cs・RecordCorrectionsEndpoints.cs）から写した。
import { cleanup, configure, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import {
  button, cannotPress, card, correctingRecord, deferred, dialog, doctor, draftRecord, draftRows, e1, field, fieldOrNull, finalizedRecord, historyItem, json, main, nav, nvHeading, openByNav, openHistory, p1, page, physician,
  press, pressIn, problem, recordsJson, recordsPath, req, seen, serve, settle, show, squash, tab, type, version, voidedNow, world, writes,
  type Call, type World,
} from './testkit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 40000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const ready = (id: string, over = {}) => draftRecord(id, { requestId: '甲', ...over })
/** 操作の結果の知らせ（種類と文）。 */
const message = () => {
  const box = main().querySelector<HTMLElement>('[data-focus="message"]')
  return { kind: box?.querySelector('[data-kind]')?.getAttribute('data-kind') ?? null, text: squash(box?.textContent ?? '') }
}
/** 自分の要求が通ったと読める文が、画面のどこにもない。 */
const claimsNothing = () => expect(page()).not.toMatch(/(確定しました|取消にしました|破棄しました|訂正をやめました|訂正を確定しました)/)
/** 左の「依頼」の段（次の見出しの前まで）。 */
const requestPane = () => squash(screen.getByRole('region', { name: '参照' }).textContent).split('身長・体重と検査の値')[0]!
const cardButton = async (mark: string, name: string) => {
  fireEvent.click(within(card(mark)).getByRole('button', { name }))
  await settle()
}
const reason = async () => type(within(await dialog()).getByRole('textbox', { name: /理由/ }), '架空の理由')

/** 別のタブが、文を直して確定した（この画面の下書きは、もう確定できない・破棄できない）。 */
function otherTabFinalizes(w: World) {
  const r = w.records[0]!
  const d = r.draft!
  r.versions.push(version(r.recordId, d.versionNumber, '【別のタブの文】', { finalizedAt: '2026-12-12T02:15:00Z', finalizeId: 'another-tab' }))
  r.draft = null
}
/** 別のタブが、下書きを破棄した。 */
const otherTabDiscards = (w: World) => {
  w.records[0]!.draft = null
}
/** 確定・破棄を、サーバーと同じ符号で断る。 */
const refusing = (code: string) => (c: Call) => (c.method === 'POST' && /\/(finalize|discard|void)$/.test(c.path) ? problem(409, code) : undefined)

describe('自分の要求が通ったと書くのは 200 のときだけ（15.11。HZ-104）', () => {
  it.each([
    ['初版', () => ready('下書き'), '内容を確かめて確定する', '確定する', 'この下書きは、別の画面で先に確定されています（11:15）。'],
    ['訂正', () => correctingRecord('下書き', { requestId: '甲' }), '内容を確かめて訂正を確定する', '訂正を確定する', 'この訂正は、別の画面で先に確定されています（11:15）。'],
  ])('HZ-104（確定。%s。409 draft-already-finalized）窓の文と違う文が別のタブで確定していたら、「確定しました」と出さず、確定されている内容を出して確かめさせる', async (_name, record, open, action, expected) => {
    const w: World = world({ requests: [req('甲', p1)], records: [record()] })
    serve(w)
    await openByNav(p1)
    await press(open)
    expect(squash((await dialog()).textContent)).toContain('S欄【下書き')
    otherTabFinalizes(w)
    w.on = refusing('draft-already-finalized')
    await pressIn(action)
    await seen(expected, '確定の窓で確かめた内容と違うことがあります。確定した内容を確かめてください。')
    claimsNothing()
    expect(message().kind).toBe('warning')
    card('S欄【別のタブの文】')
    expect(page()).not.toContain('S欄【下書き')
    expect(document.activeElement?.getAttribute('data-focus')).toBe('message')
  })

  it.each([
    ['送り直しも別のタブの確定で断られた（409）', () => problem(409, 'draft-already-finalized'), 'この下書きは、別の画面で先に確定されています（11:15）。'],
    ['送り直しの結果も分からない（500）', () => json({ status: 500 }, 500), 'この下書きは確定されています（11:15）。別の画面で確定したこともあるので、確定した内容を確かめてください。'],
  ])('HZ-104（確定。結果が分からない後、%s）「確定しました」と出さず、確定した内容を確かめさせる', async (_name, second, expected) => {
    const w: World = world({ requests: [req('甲', p1)], records: [ready('下書き')] })
    w.on = (c) => (c.path.endsWith('/finalize') ? (c.nth === 1 ? json({ status: 500 }, 500) : second()) : undefined)
    serve(w)
    await openByNav(p1)
    await press('内容を確かめて確定する')
    await pressIn('確定する')
    await seen('確定できたか確かめられませんでした。')
    otherTabFinalizes(w)
    await pressIn('確定されたか確かめる')
    await seen(expected)
    claimsNothing()
    card('S欄【別のタブの文】')
  })

  it.each([
    ['初版', () => ready('下書き'), '下書きを破棄する', 'この下書きは、別の画面で先に確定されているため、破棄できません（11:15）。確定した内容を確かめてください。残さない記録なら、［取消にする］を押してください。'],
    ['訂正', () => correctingRecord('下書き', { requestId: '甲' }), '訂正をやめる（下書きを破棄）', 'この訂正は、別の画面で先に確定されているため、破棄できません（11:15）。今の記録は第2版です。確定した内容を確かめてください。'],
  ])('HZ-104（破棄。%s。409 draft-already-finalized）別のタブで確定していたら、「破棄しました」「前の版のまま」と出さない', async (_name, record, open, expected) => {
    const w: World = world({ requests: [req('甲', p1)], records: [record()] })
    serve(w)
    await openByNav(p1)
    await press(open)
    await reason()
    otherTabFinalizes(w)
    w.on = refusing('draft-already-finalized')
    await pressIn('破棄する')
    await seen(expected)
    claimsNothing()
    for (const t of ['版のままです', 'ほかに確定した記録が']) expect(page()).not.toContain(t)
    expect(message().kind).toBe('warning')
    // 文が頼む操作が、その札にある
    expect(within(card('S欄【別のタブの文】')).queryByRole('button', { name: '取消にする' })).not.toBeNull()
  })

  it.each([
    ['初版', () => ready('下書き'), '内容を確かめて確定する', '確定する', 'この下書きは、別の画面で破棄されています。確定した記録にはなっていません。'],
    ['訂正', () => correctingRecord('下書き', { requestId: '甲' }), '内容を確かめて訂正を確定する', '訂正を確定する', 'この訂正の下書きは、別の画面で破棄されています。今の記録は第1版のままです。'],
  ])('HZ-104（確定。%s。409 draft-discarded）別のタブで破棄していたら、「まだ下書きです」とも「確定しました」とも出さない', async (_name, record, open, action, expected) => {
    const w: World = world({ requests: [req('甲', p1)], records: [record()] })
    serve(w)
    await openByNav(p1)
    await press(open)
    otherTabDiscards(w)
    w.on = refusing('draft-discarded')
    await pressIn(action)
    await seen(expected)
    claimsNothing()
    expect(page()).not.toContain('まだ下書きです')
    expect(fieldOrNull('S')).toBeNull()
  })

  it('HZ-104（破棄。訂正）200 でも、その後に別の画面で訂正が確定していたら、「前の版のまま」と出さない', async () => {
    const w: World = world({ requests: [req('甲', p1)], records: [correctingRecord('下書き', { requestId: '甲' })] })
    serve(w)
    await openByNav(p1)
    await press('訂正をやめる（下書きを破棄）')
    await reason()
    otherTabFinalizes(w)
    // 破棄済みの下書きへの送り直しは、前の結果を 200 で返す（record-corrections.md 6.5）
    w.on = (c) => (c.path.endsWith('/discard') ? json({ recordId: '下書き', versionNumber: 2, discardedAt: '2026-12-12T02:10:00Z' }) : undefined)
    await pressIn('破棄する')
    await seen('訂正をやめました（11:10）。今の記録は第2版です。')
    expect(page()).not.toContain('版のままです')
  })

  it('HZ-104（取消。409 record-already-voided）別の画面で先に取消していたら、「取消にしました」と出さず、先に付いた理由を出す', async () => {
    const w: World = world({ requests: [req('甲', p1)], records: [finalizedRecord('消す', { requestId: '甲' })] })
    serve(w)
    await openByNav(p1)
    await cardButton('【消す】', '取消にする')
    await reason()
    w.records[0]!.voiding = voidedNow('別の画面で付けた理由')
    w.on = refusing('record-already-voided')
    await pressIn('取消にする')
    await seen('この記録は、別の画面で先に取消されています（11:30）。取消の理由を確かめてください。', '別の画面で付けた理由')
    claimsNothing()
  })

  it('HZ-104 もう保存できない下書き（別のタブで確定した後）では、破棄の操作を押せない。破棄を押して初めて分かったときも、破棄の窓を出さない', async () => {
    const w: World = world({ requests: [req('甲', p1)], records: [ready('下書き')] })
    serve(w)
    await openByNav(p1)
    otherTabFinalizes(w)
    type(field('S'), '直しかけの文')
    await press('下書きを破棄する')
    await seen('この下書きは、別の画面で確定または破棄されています。')
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(cannotPress(button('下書きを破棄する')!)).toBe(true)
    expect(document.activeElement?.getAttribute('data-focus')).toBe('ended')
    // 写せるように、入力は残っている
    expect(field('S').value).toBe('直しかけの文')
    expect(writes(w, '/discard')).toEqual([])
  })

  it('15.12 確定・取消・破棄が通ったら、「完了」の知らせで出る（role=status）', async () => {
    const w = serve(world({ requests: [req('甲', p1)], records: [ready('下書き')] }))
    await openByNav(p1)
    await press('内容を確かめて確定する')
    await pressIn('確定する')
    await seen('栄養指導の記録を確定しました（10:40）。')
    expect(message().kind).toBe('done')
    expect(main().querySelector('[data-focus="message"] [role="status"]')).not.toBeNull()
    await cardButton('【下書き】', '取消にする')
    await reason()
    await pressIn('取消にする')
    await seen('栄養指導の記録を取消にしました')
    expect(message().kind).toBe('done')
    expect(w.records[0]!.voiding).not.toBeNull()
  })
})

describe('読み直しを待つ間、前の書きかけの欄を出さない（15.2。HZ-110）', () => {
  it.each([
    ['［訂正する］', finalizedRecord('済', { requestId: '甲' }), '訂正する'],
    ['［書きかけの訂正を開く］', correctingRecord('済', { requestId: '甲' }), '書きかけの訂正を開く'],
  ] as const)('HZ-110（%s）応答が遅い間は、前の書きかけの欄がなく、打てない。届いたら、訂正の欄だけが出る。前の書きかけには何も送らない', async (_name, target, action) => {
    const slow = deferred()
    const w: World = world({ requests: [req('甲', p1)], records: [draftRecord('続き', { requestId: '甲' }), { ...target }] })
    serve(w)
    await openByNav(p1)
    if (fieldOrNull('S') === null) {
      fireEvent.click(draftRows().find((r) => !r.text.includes('訂正の下書き'))!.button)
      await settle()
    }
    expect(field('S').value).toBe('S欄【続き】')
    fireEvent.click(tab(/^確定した記録/)!)
    await settle()
    let holding = true
    w.on = (c) => (holding && c.method === 'GET' && c.path === recordsPath('e-1') ? slow.promise : undefined)
    await cardButton('S欄【済】', action)
    await seen('栄養指導の記録を読み込んでいます')
    for (const letter of ['S', 'O', 'A', 'P'] as const) expect(fieldOrNull(letter), letter).toBeNull()
    expect(document.body.innerHTML).not.toContain('S欄【続き】')
    for (const name of ['下書きを保存する', '下書きを破棄する', '内容を確かめて確定する', '別の栄養指導の記録を書く']) expect(button(name), name).toBeNull()
    expect(requestPane()).not.toContain('依頼なし')
    holding = false
    await slow.resolve(json(recordsJson(w, w.encounters[0]!)))
    await waitFor(() => expect(field('S').value).toContain('【済'))
    expect(screen.getByRole('textbox', { name: /^訂正の理由/ })).toBeTruthy()
    expect(writes(w, '/draft')).toEqual([])
    expect(w.records[0]!.draft!.subjective).toBe('S欄【続き】')
  })

  it('HZ-110（読み直しに失敗）前の書きかけの欄を出したままにせず、読めなかったことを出す', async () => {
    const w: World = world({ requests: [req('甲', p1)], records: [draftRecord('続き', { requestId: '甲' }), finalizedRecord('済', { requestId: '甲' })] })
    serve(w)
    await openByNav(p1)
    fireEvent.click(tab(/^確定した記録/)!)
    await settle()
    w.on = (c) => (c.method === 'GET' && c.path === recordsPath('e-1') ? json({ status: 500 }, 500) : undefined)
    await cardButton('S欄【済】', '訂正する')
    await seen('栄養指導の記録を読み込めませんでした')
    expect(fieldOrNull('S')).toBeNull()
    expect(document.activeElement).not.toBe(document.body)
    w.on = undefined
    await press('読み直す')
    await seen('訂正の下書き（第2版）')
  })
})

describe('左の「依頼」の段（15.2。HZ-532）', () => {
  it('HZ-532 依頼のある記録を取消した後も「依頼なし」と出さず、その依頼を出す（書き直すときに選ぶ依頼が分かる）', async () => {
    serve(world({ requests: [req('甲', p1)], records: [finalizedRecord('消す', { requestId: '甲' })] }))
    await openByNav(p1)
    expect(requestPane()).toContain('目的甲')
    await cardButton('【消す】', '取消にする')
    await reason()
    await pressIn('取消にする')
    await seen('依頼は記録なしに戻りました。')
    expect(requestPane()).toContain('目的甲')
    expect(requestPane()).not.toContain('依頼なし')
  })

  it('HZ-532 取消した記録（どれも依頼なし）だけの受付では「依頼なし」と出さず、出していない理由を書く。「依頼なし」の記録があれば「依頼なし」', async () => {
    const w = serve(world({ requests: [req('甲', p1)], records: [finalizedRecord('取消済', { voiding: voidedNow() })] }))
    await openByNav(p1)
    expect(requestPane()).toBe('依頼取消していない記録がないため、依頼を出していません。')
    w.records.push(finalizedRecord('生き'))
    await press('読み直す')
    expect(requestPane()).toBe('依頼依頼なし')
  })

  it('HZ-532「依頼なし」を選んだときの知らせは、3つとも「注意」の形で出る', async () => {
    const waiting = req('待ち', p1, { acceptance: null })
    const gone = req('消えた', p1, { cancellation: { cancelledAt: '2026-12-12T01:35:00Z', cancelledBy: doctor, cause: 'mixup' } })
    serve(world({ encounters: [e1()], requests: [req('甲', p1), waiting, gone] }))
    await openByNav(p1)
    fireEvent.click(within(main()).getByRole('radio', { name: '依頼なし' }))
    await settle()
    const warnings = [...main().querySelectorAll('[data-kind="warning"]')].map((n) => squash(n.textContent))
    expect(warnings.map((t) => t.slice(0, 2))).toEqual(['注意', '注意', '注意'])
    for (const [i, t] of ['引き受けた依頼が1件', 'まだ引き受けていない依頼が1件', '依頼が1件、取消されています'].entries()) expect(warnings[i]).toContain(t)
    expect(within(main()).getByRole('button', { name: '栄養指導の一覧を開く' })).toBeTruthy()
  })

  // 画面の確認 U9。jsdom は配置を計算しないので、見える所にあるかは通し試験（web/e2e/nutrition-records-narrow.e2e.ts）で測る
  it('HZ-532「依頼なし」を選ぶと、帯に結び付けていない依頼の件数が続き、注意が見える所まで面を送る（フォーカスはラジオに残る）。1件もなければ「依頼なし」だけ', async () => {
    const scrolled: Element[] = []
    Element.prototype.scrollIntoView = function (this: Element) {
      scrolled.push(this)
    }
    try {
      const band = () => squash(button('栄養指導の記録を書き始める')!.parentElement!.textContent)
      const without = () => within(main()).getByRole('radio', { name: '依頼なし' })
      const waiting = req('待ち', p1, { acceptance: null })
      const gone = req('消えた', p1, { cancellation: { cancelledAt: '2026-12-12T01:35:00Z', cancelledBy: doctor, cause: 'mixup' } })
      serve(world({ encounters: [e1()], requests: [req('甲', p1), waiting, gone] }))
      await openByNav(p1)
      expect(scrolled).toEqual([])
      without().focus()
      fireEvent.click(without())
      await settle()
      expect(band()).toContain('依頼なし（引き受けた依頼1件・まだ引き受けていない依頼1件・取消された依頼1件）')
      expect(scrolled).toHaveLength(1)
      expect([...scrolled[0]!.querySelectorAll('[data-kind="warning"]')]).toHaveLength(3)
      expect(document.activeElement).toBe(without())
      cleanup()
      serve(world({ encounters: [e1()] }))
      await openByNav(p1)
      fireEvent.click(without())
      await settle()
      expect(band()).toBe('依頼なし栄養指導の記録を書き始める')
    } finally {
      delete (Element.prototype as { scrollIntoView?: unknown }).scrollIntoView
    }
  })
})

describe('版の見分け（15.9。UI-4-2）と、欄の名前（15.5）', () => {
  const corrected = () => finalizedRecord('直し', { requestId: '甲', versions: [version('直し', 1, '【直しの1】'), version('直し', 2, '【直しの2】')], readVersionIds: ['直し-v1'] })
  async function openAsDoctor(w: World) {
    serve(w)
    show(physician)
    await settle()
    fireEvent.click(within(nav()).getByRole('button', { name: /^栄養指導の記録・未読/ }))
    await settle()
    fireEvent.click(within(main()).getAllByRole('row').find((r) => within(r).queryAllByRole('cell').length > 0)!)
    await press('患者を開いて記録を読む')
    await nvHeading(p1)
    await settle()
  }

  it('HZ-104・UI-4-2 前の版を開いている間は、札が「訂正済み（第2版に置き換え）」で、「訂正あり（未読）」と出さない。今の版に戻ると「訂正あり（未読）」。版の並びは「読んだ」か「未読」', async () => {
    await openAsDoctor(world({ me: doctor, requests: [req('甲', p1)], records: [corrected()] }))
    expect(squash(card('S欄【直しの2】').textContent)).toContain('訂正あり（未読）')
    const rows = within(screen.getByRole('region', { name: '依頼と版' })).getAllByRole('listitem').map((r) => squash(r.textContent))
    expect(rows.map((r) => [r.slice(0, 3), r.includes('読んだ'), r.includes('未読')])).toEqual([['第2版', false, true], ['第1版', true, false]])
    await press('第1版を見る')
    const old = card('S欄【直しの1】')
    expect(old.querySelector('[data-state="superseded"]')?.textContent).toBe('訂正済み（第2版に置き換え）')
    expect(squash(old.textContent)).not.toContain('訂正あり（未読）')
    expect(squash(old.textContent)).toContain('（前の版。今の版ではありません）')
    const oldLook = old.className
    await press('今の版に戻る')
    expect(card('S欄【直しの2】').className).not.toBe(oldLook)
    expect(card('S欄【直しの2】').querySelector('[data-state="superseded"]')).toBeNull()
  })

  it('15.5 過去の記録の行と、開いた古い版で、O 欄の名前は栄養指導のもの（診察の所見と読ませない）', async () => {
    serve(world({ requests: [req('甲', p1)], records: [corrected()] }))
    await openByNav(p1)
    await openHistory()
    const nutrition = 'O（食事・体重・検査で分かったこと）'
    expect(squash(historyItem('【直しの2】').textContent)).toContain(squash(nutrition))
    fireEvent.click(within(historyItem('【直しの2】')).getByRole('button', { name: '古い版を見る' }))
    await settle()
    fireEvent.click(within(main()).getAllByRole('button', { name: 'この版を開く' }).at(-1)!)
    await seen('O欄【直しの1】')
    expect(within(main()).getAllByRole('heading', { name: nutrition })).toHaveLength(2)
    expect(page()).not.toContain('O（診察・検査で分かったこと）')
  })
})
