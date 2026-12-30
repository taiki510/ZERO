// #1126（リスクA）の受入テスト：管理栄養士の「栄養指導」（N）のうち、下書き・確定・訂正・取消・破棄（docs/specs/nutrition-records.md 15.2・15.5〜15.7・15.11・15.14）。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。架空の患者だけを使う。推測した画面の部品は testkit.test.tsx の G1〜G5。
// 試験の名前の NG-U の番号は、確かめた範囲だけを名乗る（確かめていない項目は PR の本文）。
import { cleanup, configure, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { expectAsks, expectNoAsk } from '../testing/leaveSite.test'
import {
  button, cannotPress, card, cards, colleague, correctingRecord, deferred, dialog, dietitian, draftRecord, draftRows, e1, e1old, field, fieldOrNull, fillAll, finalizeButton, finalizedRecord, form, fourFields, historyItem, json, latest, lost, main,
  minutesField, nav, nHeading, openByNav, openHistory, openN, openPatient, p1, p3, page, patientJson, plusMinutes, press, pressIn, problem, readsOf, recordsJson, recordsPath, req, seen, serve, settle, show, squash, startButton, tab, text, timeField, type, version, voidedNow, world, writes,
  type Json, type World,
} from './testkit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 40000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

/** 書き始めた直後の下書き（中身は空。サーバーが作った形のまま）。 */
const blank = (id: string, over = {}, draft = {}) => draftRecord(id, over, { subjective: '', objective: '', assessment: '', plan: '', guidanceMinutes: null, guidanceForm: null, revision: 1, ...draft })
/** 確定できる下書き（保存済み。時刻は書き始めた時刻のまま）。 */
const ready = (id: string, over = {}) => draftRecord(id, { requestId: '甲', ...over })
const save = '下書きを保存する'
const reasonDialogField = async () => within(await dialog()).getByRole<HTMLTextAreaElement>('textbox', { name: /理由/ })
const windowText = async () => squash((await dialog()).textContent)
const openWindow = async () => {
  await press('内容を確かめて確定する')
  await dialog()
}
/** その記録の札の中のボタンを押す。 */
const onCard = async (mark: string, name: string) => {
  fireEvent.click(within(card(mark)).getByRole('button', { name }))
  await settle()
}
async function openFromHistory(mark: string) {
  show(dietitian)
  await settle()
  await openPatient(p1)
  await openHistory()
  fireEvent.click(within(historyItem(mark)).getByRole('button', { name: '栄養指導の画面で開く' }))
  await nHeading(p1)
  await settle()
}

describe('下書き：空で始まり、何も写さない（15.5・前書きの5）', () => {
  it('NG-U3・CASE-01-S4 書き始めた直後は、4欄が空・時間が空・形が未選択で、確定できない理由が上から1つずつ出る。依頼・前回・値を写す操作がない', async () => {
    serve(world({ requests: [req('甲', p1)], records: [blank('空', { requestId: '甲' }), finalizedRecord('前回', { encounterId: 'e-nov', versions: [version('前回', 1, '【前回】', { clinicalAt: '2026-09-12T01:00:00Z' })] })] }))
    await openByNav(p1)
    expect(fourFields()).toEqual(['', '', '', ''])
    expect(minutesField().value).toBe('')
    expect([form('個別').checked, form('集団').checked]).toEqual([false, false])
    // 依頼と前回は左に見えているが、写すボタンはない
    await seen('目的甲', 'P欄【前回】')
    expect(within(main()).queryAllByRole('button', { name: /写す|引用|コピー|前回.*入れる/ })).toEqual([])
    for (const [reason, fix] of [
      ['時間（分）を入れてください', () => type(minutesField(), '30')],
      ['形を選んでください', () => fireEvent.click(form('集団'))],
      ['S・O・A・P のどれかを書いてください', () => type(field('O'), '食事の記録を持参')],
    ] as [string, () => void][]) {
      expect(text()).toContain(squash(reason))
      expect(cannotPress(finalizeButton()!), reason).toBe(true)
      fix()
      await settle()
      expect(text()).not.toContain(squash(reason))
    }
    await press(save)
    await waitFor(() => expect(cannotPress(finalizeButton()!)).toBe(false))
  })

  it('NG-U3（「依頼なし」の下書きの分）空で始まり、左の「依頼」にも依頼の中身が出ない', async () => {
    serve(world({ requests: [req('甲', p1)], records: [blank('空')] }))
    await openByNav(p1)
    expect(fourFields()).toEqual(['', '', '', ''])
    expect(text()).toContain('依頼なし')
    expect(text()).not.toContain('目的甲')
    expect(cannotPress(finalizeButton()!)).toBe(true)
  })

  it('NG-U5 時刻を直していなければ「書き始めた時刻のままです」が確定の窓に出る。直すと出ない。直して同じ分に戻すと、また出る', async () => {
    serve(world({ requests: [req('甲', p1)], records: [ready('時刻')] }))
    await openByNav(p1)
    // 書き始めた時刻（サーバーの時刻。10:36）が入っている
    expect(timeField().value).toBe('10:36')
    await seen('書き始めた時刻が入っています')
    const caution = squash('書き始めた時刻のままです。違うときは［やめる］で戻って直してください')
    await openWindow()
    expect(await windowText()).toContain(caution)
    expect(await windowText()).toContain('10:36')
    await pressIn('やめる')
    for (const [value, shown] of [['10:05', false], ['10:36', true]] as const) {
      type(timeField(), value)
      await press(save)
      await waitFor(() => expect(cannotPress(finalizeButton()!)).toBe(false))
      await openWindow()
      expect((await windowText()).includes(caution), value).toBe(shown)
      expect(await windowText()).toContain(value)
      await pressIn('やめる')
    }
  })

  it('NG-U5 別の日の受付の下書きでは、時刻の欄が空で、入れるまで確定できない。入れると、その受付の日の時刻として送る', async () => {
    const w = serve(world({ encounters: [e1(), e1old()], requests: [], records: [blank('まとめて', { encounterId: 'e-old' })] }))
    await openFromHistory('下書き')
    expect(timeField().value).toBe('')
    expect(text()).toContain('2026/12/10')
    fillAll()
    await settle()
    await seen('指導を始めた時刻を入れてください')
    expect(cannotPress(finalizeButton()!)).toBe(true)
    type(timeField(), '14:35')
    await press(save)
    expect(new Date(String(writes(w, '/draft').at(-1)!.body.clinicalAt)).toISOString()).toBe('2026-12-10T05:35:00.000Z')
    await waitFor(() => expect(cannotPress(finalizeButton()!)).toBe(false))
  })

  it('NG-U2（保存）送る患者・受付・版は、画面の下書きのもの。直していない時刻は、読んだ値のまま送る', async () => {
    const w = serve(world({ requests: [req('甲', p1)], records: [blank('保存', { requestId: '甲' })] }))
    await openByNav(p1)
    fillAll('朝')
    await press(save)
    await seen('保存しました')
    const sent = writes(w, '/draft').at(-1)!
    expect(sent.path).toBe('/api/nutrition-records/保存/draft')
    expect(sent.body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', subjective: 'S朝', objective: '', assessment: '', plan: 'P朝', guidanceMinutes: 30, guidanceForm: 'individual' })
    expect(sent.body.clinicalAt).toBe('2026-12-12T01:36:00Z')
    expect(w.records[0]!.draft).toMatchObject({ subjective: 'S朝', plan: 'P朝' })
  })

  it('NG-U4（S・P に文のあるテンプレート。欄に書きかけがあるとき）入れても、保存・確定を送らず、時刻・時間・形が変わらず、書きかけの後ろに足される', async () => {
    const template = {
      templateId: 't-1', scope: 'own', target: 'nutrition_guidance', name: '間食の相談（架空）', displayOrder: 1, active: true, revision: 1,
      items: [
        { section: 'subjective', kind: 'text', body: '間食の時間：（架空）', label: null, selection: null, choices: [], unit: null, decimalPlaces: null },
        { section: 'plan', kind: 'text', body: '置き換えの品：（架空）', label: null, selection: null, choices: [], unit: null, decimalPlaces: null },
      ],
    }
    const w = serve(world({ requests: [req('甲', p1)], records: [ready('雛形')], templates: [template] }))
    await openByNav(p1)
    const before = [timeField().value, minutesField().value, form('個別').checked]
    await press('テンプレート')
    const d = within(await screen.findByRole('dialog', { name: 'テンプレートを記録に入れる' }))
    // 医師の記録のテンプレートを出さない（目的の違う文を入れない）
    expect(w.calls.filter((c) => c.path === '/api/record-templates').map((c) => c.query.get('target'))).toEqual(['nutrition_guidance'])
    fireEvent.click(await d.findByRole('option', { name: /間食の相談/ }))
    for (const c of await d.findAllByRole('checkbox', { name: 'この文を入れる' })) fireEvent.click(c)
    fireEvent.click(d.getByRole('button', { name: '記録に入れる' }))
    await settle()
    expect(field('S').value).toBe('S欄【雛形】\n間食の時間：（架空）')
    expect(field('O').value).toBe('O欄【雛形】')
    expect(field('P').value).toBe('P欄【雛形】\n置き換えの品：（架空）')
    expect([timeField().value, minutesField().value, form('個別').checked]).toEqual(before)
    expect(writes(w)).toEqual([])
    await seen('テンプレートの文を S・P に足しました。まだ確定していません。')
  })
})

describe('確定（15.6）', () => {
  it('NG-U2（確定）・前書き2・HZ-001・HZ-532 窓に、患者・受付・時刻・時間・形・依頼した医師・目的・4欄が出て、2度押しでも確定は1回。確定した後は札になり、完了の知らせにフォーカスがある', async () => {
    const w = serve(world({ requests: [req('甲', p1), req('乙', p1, { requestedBy: { staffId: 'd-2', displayName: '架空 二郎' } })], records: [ready('本')] }))
    w.now = '2026-12-12T02:02:00Z' // 11:02
    await openByNav(p1)
    await openWindow()
    const t = await windowText()
    for (const x of ['架空 春子', '0000101', '1958/03/14', '09:55', '糖尿病内科', '10:36', '30分', '個別', '架空 一郎', '10:21', '目的甲', 'S欄【本】', 'O欄【本】', 'A欄【本】', 'P欄【本】']) expect(t).toContain(squash(x))
    expect(t).not.toContain('目的乙')
    expect(writes(w, '/finalize')).toEqual([])
    const ok = within(await dialog()).getByRole('button', { name: '確定する' })
    fireEvent.click(ok)
    fireEvent.click(ok)
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await settle()
    const sent = writes(w, '/finalize')
    expect(sent.map((c) => c.path)).toEqual(['/api/nutrition-records/本/finalize'])
    expect(sent[0]!.body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', expectedRevision: 2 })
    await seen('栄養指導の記録を確定しました（11:02）。', '依頼した医師の画面に「未読」と出ます。')
    expect(fieldOrNull('S')).toBeNull()
    for (const x of ['確定', '架空一郎', '30分', '個別', 'S欄【本】']) expect(squash(card('S欄【本】').textContent)).toContain(x)
    expect(squash(document.activeElement?.textContent ?? '')).toContain(squash('栄養指導の記録を確定しました'))
    expect(document.activeElement).not.toBe(document.body)
  })

  it('NG-U7（下書き・確定の窓・札）「依頼なし」が文字で出て、依頼した医師への知らせの文を出さない', async () => {
    serve(world({ requests: [req('甲', p1)], records: [draftRecord('なし')] }))
    await openByNav(p1)
    expect(text()).toContain('依頼なし')
    await openWindow()
    expect(await windowText()).toContain('依頼なし')
    await pressIn('確定する')
    await seen('栄養指導の記録を確定しました')
    expect(squash(card('S欄【なし】').textContent)).toContain('依頼なし')
    expect(page()).not.toContain('依頼した医師の画面に')
  })

  it('保存の応答を待つ間に書き足した文は、確定の窓・確定される版と食い違わない（窓に出した文と、確定された文が同じ。#1129 の取り違え）', async () => {
    const slow = deferred()
    const w: World = world({ requests: [req('甲', p1)], records: [ready('遅い')] })
    let hold = true
    w.on = (c) => (hold && c.path.endsWith('/draft') ? slow.promise : undefined)
    serve(w)
    await openByNav(p1)
    type(field('S'), '先に送った文')
    fireEvent.click(finalizeButton()!)
    fireEvent.click(screen.getByRole('button', { name: save }))
    await settle()
    type(field('S'), '後から書いた文')
    hold = false
    const r = w.records[0]!
    Object.assign(r.draft!, { subjective: '先に送った文', revision: 3 })
    await slow.resolve(json({ revision: 3, lastDraftedAt: w.now, clinicalAtOutsideServiceDate: false }))
    if (screen.queryByRole('dialog') === null) {
      // 保存できていない入力がある間は、確定に進めないか、もう一度保存してから進む
      if (cannotPress(finalizeButton()!)) await press(save)
      await waitFor(() => expect(cannotPress(finalizeButton()!)).toBe(false))
      await openWindow()
    }
    const shown = await windowText()
    await pressIn('確定する')
    await waitFor(() => expect(r.versions).toHaveLength(1))
    expect(shown).toContain(latest(r)!.subjective)
  })

  it.each([
    ['応答がない → 200', () => lost(), true],
    ['500 → 200', () => json({ status: 500 }, 500), true],
    ['符号のない 400 → 200', () => json({ status: 400 }, 400), true],
    ['応答がない → 409（別のタブが先に確定していた）', () => lost(), false],
  ] as [string, () => Response, boolean][])('NG-U12（確定。%s）言い切らず、確かめ直しは同じ要求の ID で送り、「確定していません」と出さず、読み直した状態（確定）を出す', async (_name, fail, sameRequest) => {
    const w: World = world({ requests: [req('甲', p1)], records: [ready('不明')] })
    w.on = (c) => {
      if (!c.path.endsWith('/finalize') || c.nth > 1) return undefined
      const r = w.records[0]!
      r.versions.push({ ...r.draft!, versionId: '不明-v1', finalizedAt: w.now, finalizeId: sameRequest ? c.body.requestId : 'another-tab' })
      r.draft = null
      return fail()
    }
    serve(w)
    await openByNav(p1)
    await openWindow()
    await pressIn('確定する')
    await seen('確定できたか確かめられませんでした。')
    expect(page()).not.toMatch(/確定(して|でき)(いません|ませんでした。もう一度)/)
    const reads = readsOf(w, recordsPath('e-1')).length
    await pressIn('確定されたか確かめる')
    const sent = writes(w, '/finalize')
    expect(sent).toHaveLength(2)
    expect(sent[1]!.body).toEqual(sent[0]!.body)
    await waitFor(() => expect(readsOf(w, recordsPath('e-1')).length).toBeGreaterThan(reads))
    await waitFor(() => expect(cards().some((c) => c.includes('S欄【不明】'))).toBe(true))
    expect(page()).not.toContain('確定していません')
    expect(w.records[0]!.versions).toHaveLength(1)
  })
})

describe('保存の失敗（15.11）', () => {
  it('通信の失敗では、入力を残して文を出し、確定させない。今より後の時刻・分の範囲の外は、通信の文にせず、欄の誤りとして出す', async () => {
    let broken = true
    const w: World = world({ requests: [req('甲', p1)], records: [ready('失敗')] })
    w.on = (c) => (broken && c.path.endsWith('/draft') ? json({ status: 500 }, 500) : undefined)
    serve(w)
    await openByNav(p1)
    type(field('S'), '消えては困る文')
    await press(save)
    await seen('保存できませんでした。入力は残っています。')
    expect(field('S').value).toBe('消えては困る文')
    expect(cannotPress(finalizeButton()!)).toBe(true)
    broken = false
    type(timeField(), '23:59')
    await press(save)
    await seen('今より後の時刻は入れられません。')
    expect(page()).not.toContain('通信を確かめて')
    type(timeField(), '10:36')
    type(minutesField(), '601')
    await press(save)
    await seen('1〜600 の整数で入れてください。')
    expect(cannotPress(finalizeButton()!)).toBe(true)
    type(minutesField(), '20')
    await press(save)
    await waitFor(() => expect(w.records[0]!.draft).toMatchObject({ subjective: '消えては困る文', guidanceMinutes: 20 }))
  })

  it('409（別のタブで先に保存した）では、黙って上書きせず、自分の入力と今の内容の両方を読める', async () => {
    const w = serve(world({ requests: [req('甲', p1)], records: [ready('二つ')] }))
    await openByNav(p1)
    type(field('S'), 'このタブの文')
    Object.assign(w.records[0]!.draft!, { subjective: '別のタブの文', revision: 5, lastDraftedAt: '2026-12-12T02:01:00Z' })
    await press(save)
    await seen('この下書きは、あなたが別の画面で先に保存しています（11:01）。', '別のタブの文')
    const mine = [...main().querySelectorAll('textarea')].map((x) => x.value).concat(page())
    expect(mine.some((x) => x.includes('このタブの文'))).toBe(true)
    expect(w.records[0]!.draft!.subjective).toBe('別のタブの文')
    expect(finalizeButton() === null || cannotPress(finalizeButton()!)).toBe(true)
  })
})

describe('書きかけがあっても、確定した記録の訂正・取消に着ける（15.2・15.7）', () => {
  /** 自分の下書き1つ＋自分の確定した記録1つ＋別の管理栄養士の確定した記録1つ。 */
  const mixed = (over: Partial<World> = {}) =>
    world({
      requests: [req('甲', p1)],
      records: [
        finalizedRecord('同僚の', { author: colleague, versions: [version('同僚の', 1, '【同僚の】', { clinicalAt: '2026-12-12T03:00:00Z' })] }),
        finalizedRecord('誤り', { requestId: '甲' }),
        draftRecord('続き'),
      ],
      ...over,
    })
  const draftTab = /^書きかけ/
  const doneTab = /^確定した記録（2件）/

  it('NG-U19（左の列から。保存が通信の失敗で通らないまま）タブで確定した記録に移り、取消を最後まで行える。書きかけの入力は残り、同僚の札に訂正・取消は出ない', async () => {
    const w = mixed()
    w.on = (c) => (c.path === '/api/nutrition-records/続き/draft' ? json({ status: 500 }, 500) : undefined)
    serve(w)
    await openByNav(p1)
    await waitFor(() => expect(fieldOrNull('S')).not.toBeNull())
    expect(tab(draftTab)!.textContent).toContain('1件')
    type(field('S'), 'まだ保存していない文')
    fireEvent.click(tab(doneTab)!)
    await settle()
    // 画面を離れるときと同じ保存を送る。通らなくても切り替わる
    expect(writes(w, '/draft').at(-1)!.body.subjective).toBe('まだ保存していない文')
    expect(tab(draftTab)!.textContent).toContain('保存していない入力あり')
    // 自分の札が先、同僚の札が後
    expect(cards().findIndex((c) => c.includes('【誤り】'))).toBeLessThan(cards().findIndex((c) => c.includes('【同僚の】')))
    const theirs = within(card('【同僚の】'))
    expect([theirs.queryByRole('button', { name: '訂正する' }), theirs.queryByRole('button', { name: '取消にする' })]).toEqual([null, null])
    expect(squash(card('【同僚の】').textContent)).toContain('訂正・取消は、書いた管理栄養士だけができます。')
    await onCard('【誤り】', '取消にする')
    const t = await windowText()
    for (const x of ['架空 春子', '0000101', '取消は元に戻せません', 'S欄【誤り】', '取り違えた相手の患者の氏名・患者IDを書かないでください']) expect(t).toContain(squash(x))
    expect(cannotPress(within(await dialog()).getByRole('button', { name: '取消にする' }))).toBe(true)
    type(await reasonDialogField(), '架空の取消の理由')
    await pressIn('取消にする')
    const sent = writes(w, '/void')
    expect(sent.map((c) => [c.path, c.body.patientId, c.body.encounterId, c.body.versionId, c.body.reason])).toEqual([['/api/nutrition-records/誤り/void', 'p-1', 'e-1', '誤り-v1', '架空の取消の理由']])
    expect(w.records.map((r) => [r.recordId, r.voiding !== null])).toEqual([['同僚の', false], ['誤り', true], ['続き', false]])
    // 書きかけは、画面の入力もサーバーの下書きも残る
    fireEvent.click(tab(draftTab)!)
    await waitFor(() => expect(fieldOrNull('S')?.value).toBe('まだ保存していない文'))
    expect(w.records.find((r) => r.recordId === '続き')!.draft).not.toBeNull()
  })

  it('NG-U19（過去の記録から）書きかけがあっても、書きかけでなく、選んだ記録の札が開き、訂正に進める', async () => {
    const w = serve(mixed())
    await openFromHistory('S欄【誤り】')
    expect(fieldOrNull('S')).toBeNull()
    expect(squash(card('【誤り】').textContent)).toContain('確定')
    await onCard('【誤り】', '訂正する')
    expect(writes(w, '/corrections').map((c) => [c.path, c.body.patientId, c.body.encounterId, c.body.baseVersionId])).toEqual([['/api/nutrition-records/誤り/corrections', 'p-1', 'e-1', '誤り-v1']])
    await waitFor(() => expect(fieldOrNull('S')?.value).toBe('S欄【誤り】'))
    await seen('訂正の下書き（第2版', '今の記録は第1版のままです')
  })

  it('NG-U19（訂正の下書きが先にある札）訂正・取消の代わりに［書きかけの訂正を開く］と、先にすることが出る', async () => {
    serve(world({ requests: [req('甲', p1)], records: [correctingRecord('直し', { requestId: '甲' })] }))
    await openByNav(p1)
    fireEvent.click(tab(/^確定した記録/)!)
    await settle()
    const c = within(card('S欄【直し】'))
    expect([c.queryByRole('button', { name: '訂正する' }), c.queryByRole('button', { name: '取消にする' })]).toEqual([null, null])
    expect(squash(card('S欄【直し】').textContent)).toContain('取消にするには、先に訂正をやめてください。')
    await onCard('S欄【直し】', '書きかけの訂正を開く')
    await waitFor(() => expect(fieldOrNull('S')?.value).toBe('S欄【直しの訂正】'))
  })

  it('訂正：理由がなければ確定できず、確定すると第2版になり、「訂正あり（未読）」と言い切らない（NG-U18 の訂正の分。医師が第1版を読んでいないことがある）', async () => {
    const w = serve(world({ requests: [req('甲', p1)], records: [finalizedRecord('直す', { requestId: '甲' })] }))
    await openByNav(p1)
    await onCard('【直す】', '訂正する')
    const go = '内容を確かめて訂正を確定する'
    const reason = await screen.findByRole('textbox', { name: /訂正の理由/ })
    type(field('P'), '直した計画')
    await settle()
    expect(cannotPress(button(go)!)).toBe(true)
    type(reason, '架空の書き誤り')
    await press(save)
    await waitFor(() => expect(cannotPress(button(go)!)).toBe(false))
    await press(go)
    const t = await windowText()
    for (const x of ['P欄【直す】', '直した計画', '架空の書き誤り']) expect(t).toContain(x)
    // 書き始めた時刻の注意は、訂正の窓では出さない（15.6）
    expect(t).not.toContain('書き始めた時刻のままです')
    const buttons = within(await dialog()).getAllByRole('button')
    fireEvent.click(buttons.at(-1)!)
    await seen('訂正を確定しました', '依頼した医師の画面に、未読の記録として出ます。')
    expect(page()).not.toContain('訂正あり（未読）')
    expect(w.records[0]!.versions.map((v) => [v.versionNumber, v.plan, v.correctionReason])).toEqual([[1, 'P欄【直す】', null], [2, '直した計画', '架空の書き誤り']])
    expect(squash(card('直した計画').textContent)).toContain('訂正あり（第2版）')
  })

  it.each([
    ['応答がない → 200', () => lost(), undefined],
    ['符号のない 400 → 403', () => json({ status: 400 }, 400), 403],
    ['500 → 404', () => json({ status: 500 }, 500), 404],
  ] as [string, () => Response, number | undefined][])('NG-U12（訂正の確定。%s。サーバーでは確定していた場合）「確定していない」と言い切らず、同じ要求の ID で確かめ、読み直した状態（訂正あり（第2版））を出す', async (_name, fail, second) => {
    const w: World = world({ requests: [req('甲', p1)], records: [correctingRecord('直し', { requestId: '甲' })] })
    w.on = (c) => {
      if (!c.path.endsWith('/finalize')) return undefined
      if (c.nth > 1) return second === undefined ? undefined : json({ status: second }, second)
      const r = w.records[0]!
      r.versions.push({ ...r.draft!, versionId: '直し-v2', finalizedAt: w.now, finalizeId: c.body.requestId })
      r.draft = null
      return fail()
    }
    serve(w)
    await openByNav(p1)
    await press('内容を確かめて訂正を確定する')
    fireEvent.click(within(await dialog()).getAllByRole('button').at(-1)!)
    await seen('確かめられませんでした。')
    expect(page()).not.toMatch(/確定(して|でき)(いません|ませんでした)/)
    await pressIn(/確かめる$/)
    await waitFor(() => expect(cards().some((c) => c.includes('S欄【直しの訂正】') && c.includes('訂正あり（第2版）'))).toBe(true))
    expect(page()).not.toMatch(/確定(して|でき)(いません|ませんでした)/)
    const sent = writes(w, '/finalize')
    expect(sent.length).toBeGreaterThan(1)
    for (const c of sent) expect(c.body).toEqual(sent[0]!.body)
    expect(w.records[0]!.versions).toHaveLength(2)
  })
})

describe('保存していない入力があるまま、画面を離れる・別の患者を開く（15.2・15.5・HZ-110）', () => {
  // 15.5：離れるときの保存は、診察画面の記録と同じ仕組み（先に保存し、終わってから移る。保存できなければ移らずに確かめる。exam.test.tsx の HZ-110）。
  const typed = '書き足した大事な文'
  const twoPatients = (records: World['records']) => world({ encounters: [e1(), { ...e1(), encounterId: 'e-3', who: p3 }], requests: [req('甲', p1)], records })
  const readsOfP3 = (w: World) => w.calls.filter((c) => c.path.includes('p-3') || c.path.includes('e-3'))
  const pressF2 = () => fireEvent.keyDown(document.activeElement ?? document.body, { key: 'F2' })
  const leaveDialog = () => screen.findByRole('dialog', { name: '画面を移る前に確かめてください' })
  /** 患者3 の「栄養指導」のどこにも、患者1 に書いた文がない（欄の中の文字も見る）。 */
  const nothingOfP1 = () => {
    const all = page() + [...document.querySelectorAll('textarea, input')].map((x) => (x as HTMLInputElement).value).join('')
    for (const t of [typed, '【前の人】', '目的甲']) expect(all).not.toContain(t)
  }

  it('NG-U1（保存。通るとき）・HZ-110・HZ-007 書き足した直後に別の患者を開くと、先に前の患者・受付・記録へ書き足した文を保存してから移り、次の患者の画面に前の患者の文が出ない', async () => {
    const w = serve(twoPatients([ready('前の人')]))
    await openByNav(p1)
    type(field('S'), typed)
    await openPatient(p3)
    const sent = writes(w, '/draft')
    expect(sent.length).toBeGreaterThan(0)
    for (const c of sent) {
      expect(c.path).toBe('/api/nutrition-records/前の人/draft')
      expect(c.body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', subjective: typed, plan: 'P欄【前の人】' })
    }
    // 移る前に送っている（自動の保存を待たない）
    expect(w.calls.indexOf(sent[0]!)).toBeLessThan(w.calls.indexOf(readsOfP3(w)[0]!))
    expect(w.records[0]!.draft!.subjective).toBe(typed)
    await openN(p3)
    nothingOfP1()
    expect(fieldOrNull('S')).toBeNull()
  })

  it.each([
    ['F2 で患者を探す', () => pressF2()],
    ['左の列の［過去の記録］', () => fireEvent.click(within(nav()).getByRole('button', { name: '過去の記録' }))],
    ['見出しの行の［栄養指導の一覧に戻る］', () => fireEvent.click(within(main()).getByRole('button', { name: '栄養指導の一覧に戻る' }))],
  ] as [string, () => void][])('NG-U1（保存。失敗するとき。%s）・HZ-110 移らずに確かめを出し、［この画面に残る］で入力が元のまま残り、保存し直せる', async (_name, leave) => {
    let broken = true
    const w = twoPatients([ready('前の人')])
    w.on = (c) => (broken && c.path.endsWith('/draft') ? json({ status: 500 }, 500) : undefined)
    serve(w)
    await openByNav(p1)
    type(field('S'), typed)
    leave()
    const d = await leaveDialog()
    expect(squash(d.textContent)).toContain('保存')
    expect(writes(w, '/draft').at(-1)!.body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', subjective: typed })
    fireEvent.click(within(d).getByRole('button', { name: 'この画面に残る' }))
    await settle()
    await nHeading(p1)
    expect(fourFields()).toEqual([typed, 'O欄【前の人】', 'A欄【前の人】', 'P欄【前の人】'])
    broken = false
    await press(save)
    await waitFor(() => expect(w.records[0]!.draft!.subjective).toBe(typed))
  })

  it('NG-U1（保存。失敗するとき。［確定した記録］のタブを開いているとき）・HZ-110 別の患者を探そうとしても移らずに確かめを出し、残って［書きかけ］に戻ると入力が元のまま残る', async () => {
    const w = twoPatients([finalizedRecord('済み', { requestId: '甲' }), draftRecord('前の人')])
    w.on = (c) => (c.path.endsWith('/draft') ? json({ status: 500 }, 500) : undefined)
    serve(w)
    await openByNav(p1)
    type(field('S'), typed)
    fireEvent.click(tab(/^確定した記録/)!)
    await settle()
    expect(fieldOrNull('S')).toBeNull()
    pressF2()
    const d = await leaveDialog()
    expect(squash(d.textContent)).toContain('保存')
    fireEvent.click(within(d).getByRole('button', { name: 'この画面に残る' }))
    await settle()
    await nHeading(p1)
    fireEvent.click(tab(/^書きかけ/)!)
    await waitFor(() => expect(fieldOrNull('S')?.value).toBe(typed))
  })

  it('NG-U1（保存。応答が遅いとき）・HZ-110・HZ-007 応答の前は移らず、入力が見えたまま。応答の後に移り、次の患者の画面に前の患者の文が出ない', async () => {
    const slow = deferred()
    let hold = true
    const w = twoPatients([ready('前の人')])
    w.on = (c) => (hold && c.path.endsWith('/draft') ? slow.promise : undefined)
    serve(w)
    await openByNav(p1)
    type(field('S'), typed)
    pressF2()
    await settle(200)
    expect(writes(w, '/draft')).toHaveLength(1)
    expect(screen.queryByLabelText('患者ID')).toBeNull()
    expect(fieldOrNull('S')?.value).toBe(typed)
    hold = false
    Object.assign(w.records[0]!.draft!, { subjective: typed, revision: 3 })
    await slow.resolve(json({ revision: 3, lastDraftedAt: w.now, clinicalAtOutsideServiceDate: false }))
    await screen.findByLabelText('患者ID')
    expect(readsOfP3(w)).toEqual([])
    await openPatient(p3)
    await openN(p3)
    nothingOfP1()
    expect(fieldOrNull('S')).toBeNull()
    expect(w.records[0]!.draft!.subjective).toBe(typed)
  })
})

describe('今の書きかけを保存できないまま、別の書きかけ・訂正を開く（15.2 の「別の書きかけを開くとき」）', () => {
  const typed = 'まだ保存していない文'
  const rowOf = (correction: boolean) => {
    const hit = draftRows().filter((r) => r.text.includes('訂正の下書き') === correction)
    expect(hit, correction ? '訂正の下書きの行' : '下書きの行').toHaveLength(1)
    return hit[0]!.button
  }
  const openRow = async (correction: boolean) => {
    fireEvent.click(rowOf(correction))
    await settle()
  }
  const toDone = async () => {
    fireEvent.click(tab(/^確定した記録/)!)
    await settle()
  }

  it.each([
    ['札の［訂正する］', async () => { await toDone(); await onCard('【誤り】', '訂正する') }, '誤り', 'S欄【誤り】'],
    ['札の［書きかけの訂正を開く］', async () => { await toDone(); await onCard('S欄【直し】', '書きかけの訂正を開く') }, '直し', 'S欄【直しの訂正】'],
    ['並びの［開く］', async () => { await press('書きかけの並びに戻る'); await openRow(true) }, '直し', 'S欄【直しの訂正】'],
  ] as [string, () => Promise<void>, string, string][])('NG-U19（%s）・HZ-110・HZ-532 保存できない間は開かず、訂正の作成も送らず、入力が元のまま残る。保存が通れば、入力を元の記録に保存してから開く', async (_name, open, target, opened) => {
    let broken = true
    const w: World = world({ requests: [req('甲', p1)], records: [finalizedRecord('誤り', { requestId: '甲' }), correctingRecord('直し', { requestId: '甲' }), draftRecord('続き')] })
    w.on = (c) => (broken && c.path.endsWith('/draft') ? json({ status: 500 }, 500) : undefined)
    serve(w)
    const record = (id: string) => w.records.find((r) => r.recordId === id)!
    await openByNav(p1)
    // 書きかけが2件あるので、並びから新しい下書きのほうを開く
    await openRow(false)
    await waitFor(() => expect(fieldOrNull('S')?.value).toBe('S欄【続き】'))
    type(field('S'), typed)
    await open()
    await seen('今の書きかけを保存できていないため、開いていません。［書きかけ］のタブで直してください。')
    expect(writes(w, '/corrections')).toEqual([])
    // 開こうとした記録の中身を、入力の欄に出していない
    expect([undefined, typed]).toContain(fieldOrNull('S')?.value)
    const failed = writes(w, '/draft')
    expect(failed.length).toBeGreaterThan(0)
    for (const c of failed) {
      expect(c.path).toBe('/api/nutrition-records/続き/draft')
      expect(c.body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', subjective: typed })
    }
    // ［書きかけ］に戻る（並びが出るときは、同じ下書きを開き直す）
    fireEvent.click(tab(/^書きかけ/)!)
    await settle()
    if (fieldOrNull('S') === null) await openRow(false)
    await waitFor(() => expect(fourFields()).toEqual([typed, 'O欄【続き】', 'A欄【続き】', 'P欄【続き】']))

    broken = false
    await open()
    await waitFor(() => expect(fieldOrNull('S')?.value).toBe(opened))
    expect(record('続き').draft!.subjective).toBe(typed)
    expect(record(target).draft!.subjective).toBe(opened)
    // 入力を、開いた記録のほうへ送っていない
    for (const c of writes(w, '/draft').filter((x) => x.body.subjective === typed)) expect(c.path).toBe('/api/nutrition-records/続き/draft')
    expect(writes(w, '/corrections').map((c) => c.path)).toEqual(target === '誤り' ? ['/api/nutrition-records/誤り/corrections'] : [])
  })
})

describe('取消・破棄の後（15.7）', () => {
  it.each([
    ['1件だけを取消', [], ['依頼は記録なしに戻りました。'], ['ほかに確定した記録が', '書きかけの記録が残っています']],
    ['ほかに確定した記録が残る', [finalizedRecord('残る', { requestId: '甲', encounterId: 'e-old' })], ['この依頼には、ほかに確定した記録が 1件あります。依頼は「記録なし」に戻りません。'], ['依頼は記録なしに戻りました']],
    ['ほかに書きかけだけが残る（別の受付）', [draftRecord('書きかけ', { requestId: '甲', encounterId: 'e-old', author: colleague })], ['この依頼には、書きかけの記録が残っています。'], ['依頼は記録なしに戻りました', 'ほかに確定した記録が']],
  ])('NG-U18・HZ-531（%s）完了の知らせが、残っている記録に合う', async (_name, others, some, none) => {
    serve(world({ encounters: [e1(), e1old()], requests: [req('甲', p1)], records: [finalizedRecord('消す', { requestId: '甲' }), ...others] }))
    await openFromHistory('S欄【消す】')
    await onCard('【消す】', '取消にする')
    type(await reasonDialogField(), '架空の理由')
    await pressIn('取消にする')
    await seen(...some)
    for (const t of none) expect(page()).not.toContain(squash(t))
  })

  it('NG-U18（読み直しの失敗）依頼の状態を読み直せなければ、依頼の文を出さない', async () => {
    const w: World = world({ requests: [req('甲', p1)], records: [finalizedRecord('消す', { requestId: '甲' })] })
    let voided = false
    w.on = (c) => {
      if (c.path.endsWith('/void')) voided = true
      return voided && c.path === '/api/nutrition-requests/甲' ? json({ status: 500 }, 500) : undefined
    }
    serve(w)
    await openByNav(p1)
    await onCard('【消す】', '取消にする')
    type(await reasonDialogField(), '架空の理由')
    await pressIn('取消にする')
    await waitFor(() => expect(w.records[0]!.voiding).not.toBeNull())
    await settle(100)
    for (const t of ['依頼は記録なしに戻りました', 'ほかに確定した記録が', '書きかけの記録が残っています']) expect(page()).not.toContain(t)
  })

  it('NG-U10（N の札）取消した記録の中身は、開くまで画面のどこにもない。開くと、取消の印と一緒に出る', async () => {
    serve(world({ requests: [req('甲', p1)], records: [finalizedRecord('取消済', { requestId: '甲', voiding: voidedNow() }), finalizedRecord('生き')] }))
    await openByNav(p1)
    await waitFor(() => expect(cards().some((c) => c.includes('【生き】'))).toBe(true))
    await seen('取消 1件')
    expect(document.body.innerHTML).not.toContain('【取消済】')
    await press('取消した記録を見る')
    expect(document.body.innerHTML).not.toContain('S欄【取消済】')
    await seen('架空の取消の理由')
    await press('取消した内容を見る')
    expect(squash(card('S欄【取消済】').textContent)).toContain('取消')
    expect(within(card('S欄【取消済】')).queryByRole('button', { name: /訂正する|取消にする/ })).toBeNull()
  })

  it.each([
    ['応答がない', () => lost()],
    ['500', () => json({ status: 500 }, 500)],
  ] as [string, () => Response][])('NG-U12（取消。%s。サーバーでは取消していた場合）「取消していない」と言い切らず、読み直して取消の札を出す', async (_name, fail) => {
    const w: World = world({ requests: [req('甲', p1)], records: [finalizedRecord('不明', { requestId: '甲' })] })
    w.on = (c) => {
      if (!c.path.endsWith('/void') || c.nth > 1) return undefined
      w.records[0]!.voiding = voidedNow(String(c.body.reason))
      return fail()
    }
    serve(w)
    await openByNav(p1)
    await onCard('【不明】', '取消にする')
    type(await reasonDialogField(), '架空の理由')
    await pressIn('取消にする')
    await seen('確かめられませんでした')
    expect(page()).not.toMatch(/取(り)?消(して|でき)いません/)
    await pressIn(/確かめる$/)
    await waitFor(() => expect(cards().some((c) => c.includes('【不明】') && !c.includes('取消'))).toBe(false))
    expect(w.records[0]!.voiding).not.toBeNull()
    const sent = writes(w, '/void')
    expect(new Set(sent.map((c) => c.body.requestId)).size).toBe(1)
  })

  it('破棄は理由つきで、画面の下書きの患者・受付・版を送り、破棄した後は書き始める前に戻る。残った書きかけはない', async () => {
    const w = serve(world({ requests: [req('甲', p1)], records: [ready('捨てる')] }))
    await openByNav(p1)
    await press('下書きを破棄する')
    expect(await windowText()).toContain('依頼は「引き受け済み（記録なし）」に戻ります。')
    type(await reasonDialogField(), '架空の破棄の理由')
    const buttons = within(await dialog()).getAllByRole('button')
    fireEvent.click(buttons.at(-1)!)
    await waitFor(() => expect(writes(w, '/discard')).toHaveLength(1))
    expect(writes(w, '/discard')[0]!.path).toBe('/api/nutrition-records/捨てる/discard')
    expect(writes(w, '/discard')[0]!.body).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', versionNumber: 1, attemptNumber: 1, expectedRevision: 2, reason: '架空の破棄の理由' })
    await waitFor(() => expect(fieldOrNull('S')).toBeNull())
    await seen('依頼は記録なしに戻りました。')
    expect(document.activeElement).not.toBe(document.body)
  })

  it.each([
    ['応答がない', () => lost()],
    ['500', () => json({ status: 500 }, 500)],
    ['符号のない 400', () => json({ status: 400 }, 400)],
  ] as [string, () => Response][])('NG-U12（破棄。%s。サーバーでは破棄していた場合）「破棄していない」と言い切らず、読み直して、書きかけが残っていない画面にする', async (_name, fail) => {
    const w: World = world({ requests: [req('甲', p1)], records: [ready('不明')] })
    w.on = (c) => {
      if (!c.path.endsWith('/discard')) return undefined
      // 破棄済みの下書きへの送り直しは、前の結果を 200 で返す（record-corrections.md 6.5）
      if (c.nth > 1) return json({ recordId: '不明', versionNumber: 1, discardedAt: w.now })
      w.records[0]!.draft = null
      return fail()
    }
    serve(w)
    await openByNav(p1)
    await press('下書きを破棄する')
    type(await reasonDialogField(), '架空の破棄の理由')
    fireEvent.click(within(await dialog()).getAllByRole('button').at(-1)!)
    await seen('確かめられませんでした')
    expect(page()).not.toMatch(/破棄(して|でき)(いません|ませんでした)/)
    await pressIn(/確かめる$/)
    await waitFor(() => expect(fieldOrNull('S')).toBeNull())
    expect(page()).not.toMatch(/破棄(して|でき)(いません|ませんでした)/)
    expect(document.body.innerHTML).not.toContain('S欄【不明】')
    const sent = writes(w, '/discard')
    for (const c of sent) expect(c.body).toEqual(sent[0]!.body)
  })

  it('取消した受付では、書く操作をどれも出さない（確定した記録があるときも）', async () => {
    serve(world({ encounters: [{ ...e1(), status: 'cancelled' }], requests: [req('甲', p1)], records: [finalizedRecord('残り', { requestId: '甲' })] }))
    await openFromHistory('S欄【残り】')
    card('【残り】')
    for (const name of ['訂正する', '取消にする', '別の栄養指導の記録を書く', '下書きを保存する']) expect(button(name), name).toBeNull()
    expect(startButton()).toBeNull()
  })
})

describe('患者の識別：遅れて届く応答（15.12 の1）', () => {
  it('NG-U1（受付の記録の読み）前の患者の下書きの応答が遅れて届いても、開いている患者の画面に出さない', async () => {
    const slow = deferred()
    const w: World = world({ encounters: [e1(), { ...e1(), encounterId: 'e-3', who: p3 }], requests: [req('甲', p1)], records: [ready('前の人')] })
    w.on = (c) => (c.path === recordsPath('e-1') ? slow.promise : undefined)
    serve(w)
    await openByNav(p1)
    await openPatient(p3)
    await settle(100)
    const before = main().innerHTML
    await slow.resolve(json(recordsJson(w, w.encounters[0]!)))
    expect(main().innerHTML).toBe(before)
    expect(page()).not.toContain('【前の人】')
    expect(fieldOrNull('S')).toBeNull()
  })

  it('NG-U1（［訂正する］）応答を待つ間に別の患者を開いたら、後から届いても画面を移さず、前の患者の訂正の欄を出さない（確定・取消・破棄は、送っている間は窓が開いていて患者を切り替えられない）', async () => {
    const slow = deferred()
    const w: World = world({ encounters: [e1(), { ...e1(), encounterId: 'e-3', who: p3 }], requests: [req('甲', p1)], records: [finalizedRecord('前の人', { requestId: '甲' })] })
    w.on = (c) => (c.path.endsWith('/corrections') ? slow.promise : undefined)
    serve(w)
    await openByNav(p1)
    await onCard('【前の人】', '訂正する')
    await openPatient(p3)
    await settle(100)
    const before = main().innerHTML
    w.records[0] = correctingRecord('前の人', { requestId: '甲' })
    await slow.resolve(json({ recordId: '前の人', versionNumber: 2, attemptNumber: 1, revision: 1 }, 201))
    expect(main().innerHTML).toBe(before)
    expect(page()).not.toContain('【前の人')
    expect(fieldOrNull('S')).toBeNull()
  })

  it('NG-U21（検査の値。印ごとと、1つの値に2つ重なる分）値を読むますの中で「未確認」「訂正あり（第2版）」「取り込めていない訂正あり」が出て、値は届いた文字のまま', async () => {
    const point = (id: string, valueText: string, reportId: string, over: Json = {}): Json => ({
      resultId: id, versionNumber: 1, collectedOn: '2026-12-11', reportId, valueText, valueNumeric: null, unit: '%', referenceLow: null, referenceHigh: null, referenceText: null, referenceComparison: 'not-compared', labFlag: '', correctionState: 'none', blockedCorrection: null, ...over,
    })
    const series = (code: string, points: Json[]): Json => ({ sourceId: 's-1', sourceName: '架空検査センター', itemCode: code, itemName: code, unit: '%', otherUnitSeries: [], points })
    const report = (reportId: string, reviewState: string): Json => ({
      reportId, collectedOn: '2026-12-11', reportedOn: '2026-12-12', source: { sourceId: 's-1', name: '架空検査センター' }, link: { linkNo: 1 }, reviewState, correctionState: 'none', blockedCorrection: null, hasUrgentFlag: false, hasOutOfReference: false,
    })
    const blocked = { latestRejectedAt: '2026-12-12T00:00:00Z', reason: 'x', count: 1 }
    serve(
      world({
        requests: [req('甲', p1)],
        records: [ready('値')],
        labResults: {
          patientId: 'p-1',
          pendingCount: 1,
          reports: [report('rep-1', 'pending'), report('rep-2', 'reviewed')],
          series: [
            series('検査甲', [point('a', '7.60', 'rep-1')]),
            series('検査乙', [point('b', '121', 'rep-2', { versionNumber: 2, correctionState: 'corrected' })]),
            series('検査丙', [point('c', '<0.5', 'rep-2', { blockedCorrection: blocked })]),
            series('検査丁', [point('d', '88', 'rep-1', { blockedCorrection: blocked })]),
          ],
        },
      }),
    )
    await openByNav(p1)
    await seen('検査甲', '7.60', '<0.5')
    /** 値の文字で始まるます（値を読むその場所）。 */
    const cell = (value: string) => {
      const hit = within(main()).getAllByRole('cell').filter((c) => squash(c.textContent).startsWith(value))
      expect(hit, value).toHaveLength(1)
      return squash(hit[0]!.textContent)
    }
    const marks = ['未確認', '訂正あり（第2版）', '取り込めていない訂正あり']
    const expected: [string, string[]][] = [['7.60', ['未確認']], ['121', ['訂正あり（第2版）']], ['<0.5', ['取り込めていない訂正あり']], ['88', ['未確認', '取り込めていない訂正あり']]]
    for (const [value, own] of expected) expect([value, marks.filter((m) => cell(value).includes(m))]).toEqual([value, own])
    await seen('基準範囲・検査会社の印は、この表に出していません。')
  })
})

describe('主な防御の順番の試験（種 1126）', () => {
  it('患者を切り替えながら、書き始める・書く・保存・確定・取消を乱数の順で行っても、送る患者・受付・記録は開いている患者のもので、画面に別の患者の記録・依頼が出ない', async () => {
    let seed = 1126
    const next = (n: number) => {
      seed = (seed * 48271) % 2147483647
      return seed % n
    }
    const people = [p1, { ...p1, patientId: 'p-2', patientNumber: '102', birthDate: '1961-07-02', age: 65 }]
    const w = serve(world({ encounters: [e1(), { ...e1(), encounterId: 'e-2', who: people[1]! }], requests: [req('依頼あ', people[0]!), req('依頼い', people[1]!, { encounterId: 'e-2' })] }))
    const owner = (id: string) => w.records.find((r) => r.recordId === id)!.who.patientId
    const log: string[] = []
    let who = 0
    await openByNav(people[0]!)
    let written = 0
    for (let step = 0; step < 24; step++) {
      const before = w.calls.length
      const op = next(5)
      const start = startButton()
      if (op === 0) {
        who = 1 - who
        log.push(`患者${who + 1}を開く`)
        await openPatient(people[who]!)
        fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '栄養指導' }))
        await nHeading(people[who]!)
        await settle()
      } else if (fieldOrNull('S') !== null && op < 4) {
        log.push('書いて保存')
        fillAll(`患者${who + 1}の文${step}`)
        await press(save)
        if (op === 3 && finalizeButton() !== null && !cannotPress(finalizeButton()!)) {
          log.push('確定')
          await openWindow()
          await pressIn('確定する')
        }
      } else if (start !== null) {
        log.push('書き始める')
        const mine = within(main()).getAllByRole<HTMLInputElement>('radio').find((r) => squash(r.closest('label')?.textContent ?? '').includes(who === 0 ? '目的依頼あ' : '目的依頼い'))
        if (mine !== undefined && !cannotPress(mine)) {
          fireEvent.click(mine)
          await settle()
          if (!cannotPress(startButton()!)) await press('栄養指導の記録を書き始める')
        }
      } else if (button('取消にする') !== null) {
        log.push('取消')
        fireEvent.click(within(main()).getAllByRole('button', { name: '取消にする' })[0]!)
        type(await reasonDialogField(), '架空の理由')
        await pressIn('取消にする')
      } else if (button('別の栄養指導の記録を書く') !== null) {
        log.push('別の記録')
        await press('別の栄養指導の記録を書く')
      }
      const here = `種1126 ${step + 1}手目：${log.join(' → ')}`
      const own = people[who]!.patientId
      for (const c of w.calls.slice(before).filter((x) => x.method !== 'GET' && x.path.includes('nutrition-records'))) {
        // 患者を開き直すときの保存（離れるときの保存）は、前の患者のもの。書き込みは、いつも本文の患者と記録の患者が同じ
        const target = /^\/api\/nutrition-records\/([^/]+)\//.exec(c.path)
        const expected = target !== null ? owner(target[1]!) : c.path === recordsPath('e-1') ? 'p-1' : 'p-2'
        expect(c.body.patientId, here).toBe(expected)
        if (op !== 0) expect(c.body.patientId, here).toBe(own)
        written++
      }
      for (const r of w.records) {
        const request = w.requests.find((x) => x.id === r.requestId)
        expect(request === undefined || request.who.patientId === r.who.patientId, here).toBe(true)
        for (const v of [...r.versions, ...(r.draft === null ? [] : [r.draft])]) expect(v.subjective === '' || v.subjective.includes(r.who.patientId === 'p-1' ? '患者1の文' : '患者2の文'), here).toBe(true)
      }
      const other = who === 0 ? ['患者2の文', '目的依頼い'] : ['患者1の文', '目的依頼あ']
      const all = page() + [...document.querySelectorAll('textarea')].map((t) => t.value).join('')
      for (const t of other) expect(all, here).not.toContain(t)
      w.now = plusMinutes(w.now, 1)
    }
    // 空振りでないこと：両方の患者で書き、確定まで進んでいる
    expect(written).toBeGreaterThan(5)
    expect(new Set(w.records.map((r) => r.who.patientId)).size).toBe(2)
    expect(w.records.some((r) => r.versions.length > 0), log.join(' → ')).toBe(true)
  })
})

// #1363（リスクA）の実装前の受入テスト。対象の表のほかの行と考え方は shell/leaveSite.acceptance.test.tsx。qa が書いた。
describe('#1363 受入条件1・2・HZ-110：栄養指導の下書きに保存できていない入力があるあいだだけ、ブラウザの確かめが出る', () => {
  it('開いただけでは出ない。保存に失敗している間は出て、保存し終えたら出ない', async () => {
    let broken = true
    const w = world({ requests: [req('甲', p1)], records: [ready('前の人')] })
    w.on = (c) => (broken && c.path.endsWith('/draft') ? json({ status: 500 }, 500) : undefined)
    serve(w)
    await openByNav(p1)
    await expectNoAsk('栄養指導を開いただけ')
    type(field('S'), '架空の書きかけ')
    await expectAsks('栄養指導を書いた直後')
    await press(save)
    await waitFor(() => expect(writes(w, '/draft').length).toBeGreaterThan(0))
    await expectAsks('栄養指導の保存に失敗した後')
    expect(field('S').value).toBe('架空の書きかけ')
    broken = false
    await press(save)
    await waitFor(() => expect(w.records[0]!.draft!.subjective).toBe('架空の書きかけ'))
    await expectNoAsk('栄養指導を保存した後')
  })
})

// #1386（リスクA）の実装前の受入テスト。対象の表のほかの行と考え方は shell/unsavedStayed.acceptance.test.tsx。qa が書いた。
describe('#1386 受入条件3・HZ-110：栄養指導で、捨てて移るを選んだ後に移らなかったとき、残った入力を次も確かめる', () => {
  const leave = () => screen.findByRole('dialog', { name: '画面を移る前に確かめてください' })
  const typed = '架空の書きかけ'
  /** 書いた S は保存に失敗し続ける。帯2の「同一人物の疑い」から p3 を直に開ける。p3 の読みは、はじめの1回だけ answer で終わる。 */
  const start = async (answer?: () => Response) => {
    const w = world({ requests: [req('甲', p1)], records: [ready('前の人')] })
    w.on = (c) => {
      if (c.path.endsWith('/draft')) return json({ status: 500 }, 500)
      if (c.method === 'GET' && c.path === '/api/patients/p-1') return json({ ...patientJson(p1), identityLinks: [{ linkId: 'l-1', otherPatient: p3, reason: '架空', createdAt: '2026-12-01T00:00:00Z', createdBy: colleague, removal: null }] })
      return answer !== undefined && c.method === 'GET' && c.path === '/api/patients/p-3' ? answer() : undefined
    }
    serve(w)
    await openByNav(p1)
    type(field('S'), typed)
    await settle()
    return w
  }
  const stillGuarded = async (where: string) => {
    expect(field('S').value, `${where}：移っていないのに入力が消えた`).toBe(typed)
    await expectAsks(where)
    fireEvent.click(within(nav()).getByRole('button', { name: '栄養指導の一覧' }))
    expect((await leave()).textContent).toContain(p1.name)
    await pressIn('この画面に残る')
    expect(field('S').value).toBe(typed)
  }

  it.each([
    ['別の患者を開く理由の窓で［やめる］', () => problem(403, 'access-reason-required'), true],
    ['別の患者の読み込みの失敗（500）', () => json({ status: 500 }, 500), false],
  ])('%s：P1 のまま入力が残り、次に移る前にも確かめが出る', async (how, answer, asksReason) => {
    await start(answer)
    fireEvent.click(within(screen.getByRole('region', { name: '開いている患者' })).getByRole('button', { name: /0000187/ }))
    await leave()
    await pressIn('入力を捨てて移る')
    if (asksReason) {
      await screen.findByRole('dialog', { name: /この患者を開く理由を選んでください/ })
      await pressIn('やめる')
    } else await screen.findByText(/患者の基本情報を読み込めませんでした/)
    await stillGuarded(how)
  })

  it('左の列で［栄養指導］をもう一度押す：捨てて移るかを尋ねず、入力が残り、次に移る前には確かめが出る', async () => {
    await start()
    fireEvent.click(within(nav()).getByRole('button', { name: '栄養指導' }))
    await settle()
    expect(screen.queryByRole('dialog'), '移らないのに、捨てて移るかを尋ねた').toBeNull()
    await stillGuarded('今の画面をもう一度押した')
  })
})
