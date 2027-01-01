// #1126：栄養指導の下書きでのテンプレートの呼び出し（docs/specs/nutrition-records.md 15.5・15.12、record-templates.md 14節）。開発担当が実装と一緒に書いた試験。
// 受入テスト（NG-U4）が見ない所：入れる前に戻す、書けない間、書きかけが替わったとき、保存・確定との組み合わせ、管理栄養士の画面 TP。架空の患者・文だけを使う。
import { cleanup, configure, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import {
  button, cannotPress, correctingRecord, deferred, dialog, dietitian, draftRecord, draftRows, enc, field, finalizeButton, fourFields, json, nav, openByNav, openPatient, p1, p1b, page, press, pressIn, req, seen, serve, settle, show, squash, type, world, writes,
  type Json, type World,
} from './testkit.test'
import { choices, resumeName, sides } from '../records/draftMergeKit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 40000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const textItem = (section: string, body: string): Json => ({ section, kind: 'text', body, label: null, selection: null, choices: [], unit: null, decimalPlaces: null })
const template = (over: Json = {}): Json => ({
  templateId: 't-1', scope: 'own', target: 'nutrition_guidance', name: '間食の相談（架空）', displayOrder: 1, active: true, revision: 1,
  items: [textItem('subjective', '間食の時間：（架空）\n間食の品：（架空）'), textItem('objective', '体組成：（架空）'), textItem('plan', '置き換えの品：（架空）')], ...over,
})
const ready = (id: string, over = {}) => draftRecord(id, { requestId: '甲', ...over })
const base = (over: Partial<World> = {}): World => world({ requests: [req('甲', p1)], records: [ready('雛形')], templates: [template()], ...over })

/** 窓を開いてテンプレートを選ぶ。 */
async function openWindow() {
  await press('テンプレート')
  const d = within(await dialog())
  fireEvent.click(await d.findByRole('option', { name: /間食の相談/ }))
  await d.findAllByRole('checkbox', { name: 'この文を入れる' })
  return d
}
/** S と P の文だけを選ぶ（O は選ばない）。 */
async function answer() {
  const d = await openWindow()
  const boxes = d.getAllByRole('checkbox', { name: 'この文を入れる' })
  fireEvent.click(boxes[0]!)
  fireEvent.click(boxes[2]!)
  return d
}
async function insert() {
  await answer()
  await pressIn('記録に入れる')
  await settle()
}
const undoButton = () => button('入れる前に戻す')
const before = ['S欄【雛形】', 'O欄【雛形】', 'A欄【雛形】', 'P欄【雛形】']
const after = ['S欄【雛形】\n間食の時間：（架空）\n間食の品：（架空）', 'O欄【雛形】', 'A欄【雛形】', 'P欄【雛形】\n置き換えの品：（架空）']
const label = (letter: string) => [...document.querySelectorAll('label')].find((l) => l.textContent?.startsWith(`${letter}（`))?.textContent ?? ''

describe('REQ-304・#1126：テンプレートを栄養指導の下書きに入れる', () => {
  it('窓に、開いている患者・受付・栄養指導の欄の名前が出る。選ばなかった文は入らず、足した行数が欄の名前に付き、足した最初の欄の終わりにフォーカスがある', async () => {
    serve(base())
    await openByNav(p1)
    const d = await answer()
    const t = squash((await dialog()).textContent)
    for (const x of ['架空 春子', '0000101', '1958/03/14', '入れる先：栄養指導の記録', '本日 09:55', '糖尿病内科', '下書き', 'O（食事・体重・検査で分かったこと）', '入らない項目（1件）']) expect(t).toContain(squash(x))
    expect(t).not.toContain('診察・検査で分かったこと')
    fireEvent.click(d.getByRole('button', { name: '記録に入れる' }))
    await settle()
    expect(fourFields()).toEqual(after)
    expect([label('S'), label('O'), label('A'), label('P')]).toEqual(['S（患者の訴え）＋2行', 'O（食事・体重・検査で分かったこと）', 'A（評価）', 'P（計画）＋1行'])
    expect(document.activeElement).toBe(field('S'))
    expect(field('S').selectionStart).toBe(after[0]!.length)
  })

  it('［やめる］で閉じただけでは、4欄も変わらず、保存も送らない。答えがあれば捨てるかを確かめる', async () => {
    const w = serve(base())
    await openByNav(p1)
    await answer()
    await pressIn('やめる')
    await pressIn('答えを捨てて閉じる')
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(fourFields()).toEqual(before)
    expect(writes(w)).toEqual([])
    expect(undoButton()).toBeNull()
  })

  it('［入れる前に戻す］で直前の文に戻り、ボタンと行数が消え、フォーカスは［テンプレート］に移る', async () => {
    serve(base())
    await openByNav(p1)
    await insert()
    fireEvent.click(undoButton()!)
    await settle()
    expect(fourFields()).toEqual(before)
    expect(undoButton()).toBeNull()
    expect(label('S')).toBe('S（患者の訴え）')
    expect(document.activeElement).toBe(button('テンプレート'))
    await seen('入れる前に戻しました。')
  })

  it('［入れる前に戻す］は、欄を手で直す・［下書きを保存する］を押すと消える（書き足した文まで戻さない）', async () => {
    const w = serve(base())
    await openByNav(p1)
    await insert()
    type(field('A'), '書き足した評価')
    await settle()
    expect(undoButton()).toBeNull()
    expect(label('S')).toBe('S（患者の訴え）')
    await insert()
    expect(undoButton()).not.toBeNull()
    await press('下書きを保存する')
    await waitFor(() => expect(undoButton()).toBeNull())
    expect(w.records[0]!.draft).toMatchObject({ subjective: `${after[0]}\n間食の時間：（架空）\n間食の品：（架空）`, assessment: '書き足した評価' })
  })

  it('自動の保存では消えず、その後に戻すと、戻した文が次の保存で送られる', async () => {
    const w = serve(base())
    await openByNav(p1)
    await insert()
    await waitFor(() => expect(w.records[0]!.draft!.subjective).toBe(after[0]), { timeout: 8000 })
    fireEvent.click(undoButton()!)
    await waitFor(() => expect(w.records[0]!.draft!.subjective).toBe(before[0]), { timeout: 8000 })
    expect(fourFields()).toEqual(before)
  })

  it('HZ-175 確定の窓には、入れて保存した文が出る。入れただけ（保存の前）では確定できない', async () => {
    serve(base())
    await openByNav(p1)
    await insert()
    expect(cannotPress(finalizeButton()!)).toBe(true)
    await press('下書きを保存する')
    await waitFor(() => expect(cannotPress(finalizeButton()!)).toBe(false))
    await press('内容を確かめて確定する')
    expect(squash((await dialog()).textContent)).toContain(squash('置き換えの品：（架空）'))
  })
})

describe('REQ-304・#1126：書けない間・書きかけが替わったときは入れない（HZ-104・HZ-175）', () => {
  it('窓を開いている間に、自動の保存で「別の画面で確定された」と分かったら、理由が出て入れられず、4欄は変わらない', async () => {
    const w = base()
    serve(w)
    await openByNav(p1)
    type(field('A'), '書き足した評価')
    // 別の画面で確定された
    const r = w.records[0]!
    r.versions.push({ ...r.draft!, versionId: '雛形-v1', finalizedAt: w.now })
    r.draft = null
    const d = await answer()
    await waitFor(() => expect(writes(w, '/draft').length).toBeGreaterThan(0), { timeout: 8000 })
    await waitFor(() => expect(cannotPress(d.getByRole('button', { name: '記録に入れる' }))).toBe(true))
    expect(squash((await dialog()).textContent)).toContain(squash('入れられない理由：この記録は、いまこの画面から書けません。'))
    fireEvent.click(d.getByRole('button', { name: '記録に入れる' }))
    await settle()
    expect(fourFields()).toEqual([before[0], before[1], '書き足した評価', before[3]])
    await pressIn('やめる')
    await pressIn('答えを捨てて閉じる')
    expect(cannotPress(button('テンプレート')!)).toBe(true)
  })

  it('#1598 別の画面の保存と重なると、［入れる前に戻す］は消え、残す文を選ぶ間は［テンプレート］も押せない。選んで書き続けると、入れた文が残り［テンプレート］がまた押せる', async () => {
    const w = base()
    serve(w)
    await openByNav(p1)
    await insert()
    Object.assign(w.records[0]!.draft!, { subjective: '別のタブの文', revision: 5, lastDraftedAt: '2026-12-12T02:01:00Z' })
    // 自動の保存で衝突する（［下書きを保存する］を押すと、戻すボタンは先に消える）
    await waitFor(() => expect(page()).toContain('この下書きは、別の画面であなたが11:01に保存しています'), { timeout: 8000 })
    expect(undoButton()).toBeNull()
    expect(button('テンプレート') === null || cannotPress(button('テンプレート')!)).toBe(true)
    expect(choices()).toEqual(['S（患者の訴え）'])
    fireEvent.click(sides('S（患者の訴え）').mine)
    await press(resumeName)
    await settle()
    expect(undoButton()).toBeNull()
    expect(fourFields()).toEqual(after)
    expect(cannotPress(button('テンプレート')!)).toBe(false)
  })

  it('別の書きかけ（訂正の下書き）を開くと、窓の入れる先が替わり、［入れる前に戻す］は持ち越さない。元の書きかけに戻っても出ない', async () => {
    const w = serve(base({ records: [ready('雛形'), correctingRecord('直し')] }))
    await openByNav(p1)
    const openRow = async (part: string) => {
      const row = await waitFor(() => {
        const hit = draftRows().filter((x) => x.text.includes(part))
        expect(hit).toHaveLength(1)
        return hit[0]!
      })
      fireEvent.click(row.button)
      await settle()
    }
    await openRow('依頼：')
    await insert()
    expect(fourFields()).toEqual(after)
    await press('書きかけの並びに戻る')
    await openRow('訂正')
    await waitFor(() => expect(field('S').value).toBe('S欄【直しの訂正】'))
    expect(undoButton()).toBeNull()
    expect(label('S')).toBe('S（患者の訴え）')
    await openWindow()
    expect(squash((await dialog()).textContent)).toContain('（訂正の下書き第2版）')
    await pressIn('やめる')
    await press('書きかけの並びに戻る')
    await openRow('依頼：')
    await waitFor(() => expect(fourFields()).toEqual(after))
    expect(undoButton()).toBeNull()
    // 入れた文は、入れた書きかけにだけ保存される
    expect(w.records.map((r) => r.draft!.subjective)).toEqual([after[0], 'S欄【直しの訂正】'])
  })

  it('TV-5(1) と同じ形：中身の応答が遅れている間に別の患者を開くと、後から届いても窓も文も出ない', async () => {
    const slow = deferred()
    const w = base({ encounters: [enc('e-1', p1), enc('e-2', p1b)], records: [ready('雛形'), draftRecord('次の人', { who: p1b, encounterId: 'e-2' })] })
    w.on = (c) => (c.path === '/api/record-templates/t-1' ? slow.promise : undefined)
    serve(w)
    await openByNav(p1)
    await press('テンプレート')
    fireEvent.click(await within(await dialog()).findByRole('option', { name: /間食の相談/ }))
    await pressIn('やめる')
    await openPatient(p1b)
    fireEvent.click(within(nav()).getByRole('button', { name: '栄養指導' }))
    await waitFor(() => expect(field('S').value).toBe('S欄【次の人】'))
    await slow.resolve(json(template()))
    await settle()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(fourFields()).toEqual(['S欄【次の人】', 'O欄【次の人】', 'A欄【次の人】', 'P欄【次の人】'])
    expect(page()).not.toContain(squash('間食の時間：（架空）'))
  })
})

describe('REQ-304・#1126：管理栄養士が自分のテンプレートを作る（画面 TP）', () => {
  it('左の列の［記録のテンプレート］から開き、栄養指導の記録のものだけを読んで作れる。欄の名前と案内は栄養指導のもの', async () => {
    const w = base({ templates: [] })
    w.on = (c) => (c.method === 'POST' && c.path === '/api/record-templates' ? json({ templateId: 't-new', revision: 1 }, 201) : undefined)
    serve(w)
    show(dietitian)
    await settle()
    fireEvent.click(within(nav()).getByRole('button', { name: '記録のテンプレート' }))
    await seen('自分のテンプレートはまだありません。', '使う場所：栄養指導の記録', '体重や検査の値は、テンプレートに入れないでください。')
    expect(w.calls.filter((c) => c.path === '/api/record-templates').map((c) => c.query.get('target'))).toEqual(['nutrition_guidance'])
    await press('新しいテンプレートを作る')
    type(screen.getByRole('textbox', { name: '名前' }), '間食の相談（架空）')
    await press('決まった文を足す')
    const item = within(screen.getByRole('group', { name: '項目 1' }))
    expect(within(item.getByRole('combobox', { name: '入れる欄' })).getAllByRole('option').map((o) => o.textContent)).toEqual(['S（患者の訴え）', 'O（食事・体重・検査で分かったこと）', 'A（評価）', 'P（計画）'])
    expect(screen.getByRole('checkbox', { name: '栄養指導で使う' })).toBeTruthy()
    type(item.getByRole('textbox', { name: '文' }), '間食の時間：（架空）')
    await press('テンプレートを保存する')
    const sent = w.calls.filter((c) => c.method === 'POST' && c.path === '/api/record-templates')
    expect(sent.map((c) => c.body)).toMatchObject([{ target: 'nutrition_guidance', name: '間食の相談（架空）', items: [{ section: 'subjective', kind: 'text', body: '間食の時間：（架空）' }] }])
  })
})
