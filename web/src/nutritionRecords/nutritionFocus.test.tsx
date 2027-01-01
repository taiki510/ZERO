// 栄養指導の画面で、押したボタンが消える・押せなくなる操作の後のフォーカスの行き先（#1126。docs/specs/nutrition-records.md 15.11・15.12、UI-7-6）。
// PR #1160 の動作確認の必須の指摘（M1・M2）を直したときに、開発担当が足した。画面の部品と偽の API は testkit.test.tsx。架空の患者だけを使う。
// fireEvent.click はフォーカスを移さないので、押す前にボタンへフォーカスを置く（置かないと、ボタンが消えて body に落ちることが試されない）。
import { act, cleanup, configure, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import {
  button, cannotPress, correctingRecord, deferred, doctor, draftRecord, draftRows, e1, field, fieldOrNull, finalizedRecord, json, linkablePath, main, nav, nvHeading, openByNav, p1, page, physician, press, problem, recordsJson, recordsPath, req,
  requestJson, seen, serve, settle, show, squash, tab, type, version, versionJson, versionsJson, voidedNow, world, writes,
  type World,
} from './testkit.test'
import { choices, resumeName, sides } from '../records/draftMergeKit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 40000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const focused = () => document.activeElement?.getAttribute('data-focus') ?? document.activeElement?.tagName
/** キーボードで押す：フォーカスを置いてから押す。 */
const pressFocused = async (b: HTMLElement) => {
  act(() => b.focus())
  expect(document.activeElement).toBe(b)
  fireEvent.click(b)
  await settle()
}
const pressByKey = async (name: string) => pressFocused(await screen.findByRole('button', { name }))

const oneDraft = (): World => world({ requests: [req('甲', p1)], records: [draftRecord('下書き', { requestId: '甲' })] })
/** 別のタブが、同じ下書きを保存した。 */
const otherTabSaves = (w: World) => {
  const d = w.records[0]!.draft!
  Object.assign(d, { subjective: '別のタブの文', revision: d.revision + 1, lastDraftedAt: '2026-12-12T02:01:00Z' })
}
const otherTabDiscards = (w: World) => {
  w.records[0]!.draft = null
}
const otherTabFinalizes = (w: World) => {
  const r = w.records[0]!
  r.versions.push(version(r.recordId, 1, '【別のタブの文】', { finalizedAt: '2026-12-12T02:15:00Z' }))
  r.draft = null
}
/** 書いて［下書きを保存する］を押し、衝突の知らせを出す。 */
async function intoConflict(w: World) {
  serve(w)
  await openByNav(p1)
  otherTabSaves(w)
  type(field('S'), 'この画面の文')
  await pressByKey('下書きを保存する')
  await seen('この下書きは、別の画面であなたが 11:01 に保存しています')
}
/** 両方で変わった欄の残す文を選ぶ。その後の［選んだ内容で書き続ける］は、試験ごとに押す（#1598）。 */
async function choose(side: 'other' | 'mine') {
  for (const label of choices()) fireEvent.click(sides(label)[side])
  await settle()
}

describe('動作確認 M1：押したボタンが消えても、フォーカスを body に落とさない（15.12。UI-7-6）', () => {
  it('［書きかけの並びに戻る］：並びの見出し「この受付の書きかけ」へ移る（［訂正する］で書きかけが2件になった後）', async () => {
    serve(world({ requests: [req('甲', p1)], records: [draftRecord('続き', { requestId: '甲' }), finalizedRecord('済', { requestId: '甲' })] }))
    await openByNav(p1)
    fireEvent.click(tab(/^確定した記録/)!)
    await settle()
    await pressByKey('訂正する')
    await waitFor(() => expect(focused()).toBe('reason'))
    await pressByKey('書きかけの並びに戻る')
    expect(draftRows()).toHaveLength(2)
    expect(document.activeElement).toBe(within(main()).getByRole('heading', { name: 'この受付の書きかけ' }))
  })

  it('この画面の文を選んで［選んだ内容で書き続ける］：保存を待つ間も、保存できた後も S の欄にあり、保存できたことが帯に出る', async () => {
    const w = oneDraft()
    await intoConflict(w)
    const slow = deferred()
    w.on = (c) => (c.path.endsWith('/draft') ? slow.promise : undefined)
    await choose('mine')
    await pressByKey(resumeName)
    await seen('保存しています…')
    expect(document.activeElement).toBe(field('S'))
    await slow.resolve(json({ revision: 4, lastDraftedAt: '2026-12-12T02:05:00Z', clinicalAtOutsideServiceDate: false }))
    await seen('保存しました（11:05）')
    expect(document.activeElement).toBe(field('S'))
    expect(writes(w, '/draft').at(-1)!.body).toMatchObject({ expectedRevision: 3, subjective: 'この画面の文' })
  })

  it.each([
    ['また別の画面で、S を別の文に直されていた', (w: World) => { otherTabSaves(w); w.records[0]!.draft!.subjective = '別のタブで直した文' }, 'conflict'],
    ['また別の画面で保存されていたが、S は選んだときに見た文のまま', otherTabSaves, 'S'],
    ['別の画面で破棄されていた', otherTabDiscards, 'ended'],
  ])('［選んだ内容で書き続ける］の保存が断られた（%s）：その知らせへ移り、入力は残る', async (_name, meanwhile, to) => {
    const w = oneDraft()
    await intoConflict(w)
    meanwhile(w)
    if (to === 'ended') w.on = (c) => (c.path.endsWith('/draft') ? problem(409, 'draft-discarded') : undefined)
    await choose('mine')
    await pressByKey(resumeName)
    await waitFor(() => expect(focused()).toBe(to))
    if (to !== 'conflict') expect(field('S').value).toBe('この画面の文')
    else expect(page()).toContain('この画面の文')
  })

  it('別の画面の文を選んで［選んだ内容で書き続ける］：S の欄へ移り、別の画面の文が入っている', async () => {
    await intoConflict(oneDraft())
    await choose('other')
    await pressByKey(resumeName)
    expect(document.activeElement).toBe(field('S'))
    expect(field('S').value).toBe('別のタブの文')
  })

  it.each([
    ['そのまま待つ', null, 'conflict'],
    ['待つ間に［栄養指導の一覧に戻る］へ移った', () => button('栄養指導の一覧に戻る')!, 'BUTTON'],
    ['待つ間に S の欄へ移ったが、その欄は選ぶ形に変わった', () => field('S'), 'conflict'],
  ])('先に保存した内容を読めなかったときの［読み直す］（%s）：読めたら、両方で変わった欄を選ぶ知らせへ移る。別の操作へ移っていたら動かさない', async (_name, moves, to) => {
    const w = oneDraft()
    let holding: Promise<Response> | Response = json({ status: 500 }, 500)
    w.on = (c) => (c.method === 'GET' && c.path === recordsPath('e-1') && writes(w, '/draft').length > 0 ? holding : undefined)
    serve(w)
    await openByNav(p1)
    otherTabSaves(w)
    type(field('S'), 'この画面の文')
    await pressByKey('下書きを保存する')
    await seen('先に保存した内容を読み込めませんでした。')
    const slow = deferred()
    holding = slow.promise
    await pressByKey('読み直す')
    if (moves !== null) act(() => moves().focus())
    await slow.resolve(json(recordsJson(w, w.encounters[0]!)))
    await seen('別のタブの文')
    expect(focused()).toBe(to)
  })

  it.each([
    ['別の画面で破棄', otherTabDiscards, 'draft-discarded', '取消していない記録はありません。'],
    ['別の画面で確定', otherTabFinalizes, 'draft-already-finalized', 'S欄【別のタブの文】'],
  ])('［入力を捨てて読み直す］（%s）：読み直しを待つ間も、読めた後も、患者を書いた見出しにある', async (_name, meanwhile, code, after) => {
    const w = oneDraft()
    serve(w)
    await openByNav(p1)
    meanwhile(w)
    w.on = (c) => (c.path.endsWith('/draft') ? problem(409, code) : undefined)
    type(field('S'), 'この画面の文')
    await pressByKey('下書きを保存する')
    await seen('この下書きは、別の画面で確定または破棄されています。')
    const slow = deferred()
    w.on = (c) => (c.method === 'GET' && c.path === recordsPath('e-1') ? slow.promise : undefined)
    await pressByKey('入力を捨てて読み直す')
    expect(focused()).toBe('heading')
    await slow.resolve(json(recordsJson(w, w.encounters[0]!)))
    await seen(after)
    expect(fieldOrNull('S')).toBeNull()
    expect(focused()).toBe('heading')
  })

  it.each([
    ['書きかけの有無', linkablePath(p1), '書きかけの記録があるか確かめられませんでした。', () => world({ requests: [req('甲', p1)] })],
    ['選んだ受付の記録', recordsPath('e-1'), '受付の記録を読み込めませんでした', () => world({ requests: [req('甲', p1)] })],
  ])('読めなかったときの［読み直す］（%s）：読めたら見出しへ移る', async (_name, path, failed, make) => {
    const w = make()
    let fails = true
    w.on = (c) => (fails && c.path === path ? json({ status: 500 }, 500) : undefined)
    serve(w)
    await openByNav(p1)
    await seen(failed)
    fails = false
    // 左の「依頼」の段にも［読み直す］がありうるので、右の面のものを押す
    await pressFocused(within(screen.getByRole('region', { name: '栄養指導の記録' })).getByRole('button', { name: '読み直す' }))
    await waitFor(() => expect(page()).not.toContain(squash(failed)))
    expect(focused()).toBe('heading')
  })

  it('［別の日の受付を選ぶ］：「指導した受付」の見出しへ移る', async () => {
    serve(world({ encounters: [e1(), { ...e1(), encounterId: 'e-0', serviceDate: '2026-12-10', acceptedAt: '2026-12-10T00:55:00Z' }], requests: [req('甲', p1)] }))
    await openByNav(p1)
    await pressByKey('別の日の受付を選ぶ')
    expect(button('別の日の受付を選ぶ')).toBeNull()
    expect(focused()).toBe('start')
  })
})

describe('動作確認 M2：［下書きを保存する］を押して、もう保存できないと分かったとき（15.11）', () => {
  it.each([
    ['別の画面で破棄（初版）', () => draftRecord('下書き', { requestId: '甲' }), otherTabDiscards, 'draft-discarded'],
    ['別の画面で確定（初版）', () => draftRecord('下書き', { requestId: '甲' }), otherTabFinalizes, 'draft-already-finalized'],
    ['別の画面で訂正をやめた（訂正の下書き）', () => correctingRecord('下書き', { requestId: '甲' }), otherTabDiscards, 'draft-discarded'],
  ])('HZ-110（%s）フォーカスは知らせへ移り、保存・破棄・確定のどれも押せない。入力は写せるように残り、もう一度は送らない', async (_name, record, meanwhile, code) => {
    const w = world({ requests: [req('甲', p1)], records: [record()] })
    serve(w)
    await openByNav(p1)
    meanwhile(w)
    w.on = (c) => (c.path.endsWith('/draft') ? problem(409, code) : undefined)
    type(field('S'), '直しかけの文')
    await pressByKey('下書きを保存する')
    await seen('この下書きは、別の画面で確定または破棄されています。この入力は、もう保存できません。')
    expect(focused()).toBe('ended')
    for (const name of [/^下書きを保存する$/, /^(下書きを破棄する|訂正をやめる（下書きを破棄）)$/, /^内容を確かめて/]) expect(cannotPress(button(name)!), String(name)).toBe(true)
    fireEvent.click(button('下書きを保存する')!)
    await settle()
    expect(writes(w, '/draft')).toHaveLength(1)
    expect(field('S').value).toBe('直しかけの文')
  })

  it('別の画面で先に保存していただけのとき：選ぶ知らせへ移り、次に押すもの（欄の［この文にする］）が画面にある', async () => {
    await intoConflict(oneDraft())
    expect(focused()).toBe('conflict')
    expect(choices()).toEqual(['S（患者の訴え）'])
    for (const b of Object.values(sides('S（患者の訴え）'))) expect(cannotPress(b)).toBe(false)
  })
})

// PR #1160 のコードレビュー M7・R2：保存の応答を待つ間に、職員は窓を開いたり別の欄・タブへ移ったりできる。遅れて届いた断りが、そこからフォーカスを奪わない。
describe('保存の応答を待つ間に別の操作をしたとき：断られても、窓の後ろや前の場所へフォーカスを移さない（15.12。UI-7-6）', () => {
  /** 書いて保存を押し、応答を止めておく。refuse で、別のタブが先に保存していた断りを届ける。 */
  async function savingSlowly(w: World, pressSave: () => Promise<void>) {
    const slow = deferred()
    w.on = (c) => (c.path.endsWith('/draft') ? slow.promise : undefined)
    await pressSave()
    await seen('保存しています…')
    return { refuse: () => slow.resolve(problem(409, 'draft-revision-conflict', { currentRevision: 9, lastDraftedAt: '2026-12-12T02:01:00Z' })), answer: slow.resolve }
  }
  async function writeAndSave() {
    const w = oneDraft()
    serve(w)
    await openByNav(p1)
    type(field('S'), 'この画面の文')
    otherTabSaves(w)
    return savingSlowly(w, () => pressByKey('下書きを保存する'))
  }
  const conflictSeen = () => seen('この下書きは、別の画面であなたが 11:01 に保存しています')

  it('M7・#1598 ［下書きを破棄する］を押した：保存が重なっていたら破棄の窓を開かず、何も破棄していないと知らせ、その知らせへ移る。両方の文を残す', async () => {
    const { refuse } = await writeAndSave()
    await pressByKey('下書きを破棄する')
    expect(document.activeElement, '待つ間は押せなくなり、フォーカスが body に落ちる（ブラウザと同じ）').toBe(document.body)
    await refuse()
    await conflictSeen()
    await settle()
    expect(screen.queryByRole('dialog')).toBeNull()
    await seen('何も破棄していません。', 'この画面の文', '別のタブの文')
    expect(focused()).toBe('conflict')
  })

  it.each([
    ['保存できた', () => json({ revision: 4, lastDraftedAt: '2026-12-12T02:05:00Z', clinicalAtOutsideServiceDate: false })],
    ['429 で断られた', () => problem(429, 'too-many-requests')],
  ])('M7 ［下書きを破棄する］を押した（重ならず、%s）：保存の答えの後に開いた破棄の窓の見出しにあり、Esc で窓が閉じて［下書きを破棄する］に戻る', async (_name, reply) => {
    const w = oneDraft()
    serve(w)
    await openByNav(p1)
    type(field('S'), 'この画面の文')
    const { answer } = await savingSlowly(w, () => pressByKey('下書きを保存する'))
    await pressByKey('下書きを破棄する')
    expect(document.activeElement, '待つ間は押せなくなり、フォーカスが body に落ちる（ブラウザと同じ）').toBe(document.body)
    await answer(reply())
    const win = await screen.findByRole('dialog')
    await settle()
    expect(document.activeElement).toBe(within(win).getAllByRole('heading')[0])
    fireEvent.keyDown(document.activeElement!, { key: 'Escape' })
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(document.activeElement).toBe(button('下書きを破棄する'))
  })

  it('M7 別の書きかけを開く前の保存が断られ、「保存できていません」の知らせが出た：開いている取消の窓の後ろへは移さない', async () => {
    const w = world({ requests: [req('甲', p1)], records: [draftRecord('続き', { requestId: '甲' }), correctingRecord('直し中', { requestId: '甲' }), finalizedRecord('済', { requestId: '甲' })] })
    serve(w)
    await openByNav(p1)
    await pressFocused(draftRows().find((r) => !r.text.includes('訂正'))!.button)
    expect(field('S').value).toContain('【続き】')
    type(field('S'), 'この画面の文')
    const slow = deferred()
    w.on = (c) => (c.path.endsWith('/draft') ? slow.promise : undefined)
    fireEvent.click(tab(/^確定した記録/)!)
    await waitFor(() => expect(writes(w, '/draft')).toHaveLength(1))
    await pressByKey('書きかけの訂正を開く')
    await pressByKey('取消にする')
    const win = await screen.findByRole('dialog')
    await slow.resolve(json({ status: 500 }, 500))
    await waitFor(() => expect(main().querySelector('[data-focus="message"]')).not.toBeNull())
    await settle()
    expect(win.contains(document.activeElement)).toBe(true)
  })

  it.each([
    ['［栄養指導の一覧に戻る］', () => button('栄養指導の一覧に戻る')!],
    ['［確定した記録］のタブ', () => tab(/^確定した記録/)!],
  ])('R2 ［下書きを保存する］の後に%sへ移った：断られても、そこにある', async (_name, to) => {
    const w = world({ requests: [req('甲', p1)], records: [draftRecord('下書き', { requestId: '甲' }), finalizedRecord('済', { requestId: '甲' })] })
    serve(w)
    await openByNav(p1)
    if (fieldOrNull('S') === null) await pressFocused(draftRows()[0]!.button)
    type(field('S'), 'この画面の文')
    const d = w.records[0]!.draft!
    Object.assign(d, { subjective: '別のタブの文', revision: d.revision + 1, lastDraftedAt: '2026-12-12T02:01:00Z' })
    const { refuse } = await savingSlowly(w, () => pressByKey('下書きを保存する'))
    const there = to()
    act(() => there.focus())
    if (there.getAttribute('role') === 'tab') fireEvent.click(there)
    await refuse()
    await settle()
    expect(document.activeElement).toBe(to())
    if (there.getAttribute('role') === 'tab') fireEvent.click(tab(/^書きかけ/)!)
    await conflictSeen()
  })

  it('R2 時刻の誤りで断られた：待つ間に移った O の欄にあり、続きの字が時刻の欄に入らない。誤りの文は時刻の欄に出る', async () => {
    const w = oneDraft()
    serve(w)
    await openByNav(p1)
    type(field('S'), 'この画面の文')
    const { answer } = await savingSlowly(w, () => pressByKey('下書きを保存する'))
    act(() => field('O').focus())
    await answer(json({ title: 'x', status: 400, errors: { clinicalAt: ['今より後の日時は入れられません'] } }, 400))
    await seen('今より後の時刻は入れられません。')
    await settle()
    expect(document.activeElement).toBe(field('O'))
  })

  it.each([
    ['そのまま待つと、時刻の欄へ移る', false, 'time'],
    ['待つ間に S の欄を書き足していれば、S の欄から動かさない', true, 'S'],
  ])('R2 ［選んだ内容で書き続ける］の保存が時刻の誤りで断られた：%s', async (_name, adds, to) => {
    const w = oneDraft()
    await intoConflict(w)
    await choose('mine')
    const { answer } = await savingSlowly(w, () => pressByKey(resumeName))
    expect(document.activeElement).toBe(field('S'))
    if (adds) type(field('S'), 'この画面の文と続き')
    await answer(json({ title: 'x', status: 400, errors: { clinicalAt: ['今より後の日時は入れられません'] } }, 400))
    await seen('今より後の時刻は入れられません。')
    await settle()
    expect(focused()).toBe(to)
  })

  it.each([
    ['そのまま待つと、その知らせへ移る', false, 'ended'],
    ['待つ間に S の欄へ移っていれば、動かさない', true, 'S'],
  ])('R2 ［下書きを破棄する］の前の保存で、もう保存できないと分かった（窓は出さない）：%s', async (_name, moves, to) => {
    const w = oneDraft()
    serve(w)
    await openByNav(p1)
    type(field('S'), 'この画面の文')
    otherTabDiscards(w)
    const { answer } = await savingSlowly(w, () => pressByKey('下書きを破棄する'))
    if (moves) act(() => field('S').focus())
    await answer(problem(409, 'draft-discarded'))
    await seen('この下書きは、別の画面で確定または破棄されています。')
    await settle()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(focused()).toBe(to)
  })
})

// PR #1160 の画面の確認 U8：記録を読む画面（NV）と、読めなかった段の［読み直す］。
describe('U8：記録を読む画面で押すと消えるボタンの後も、フォーカスを body に落とさない（15.9・15.12。UI-7-6）', () => {
  const reading = (): World =>
    world({ me: doctor, requests: [req('甲', p1)], records: [finalizedRecord('直し', { requestId: '甲', versions: [version('直し', 1, '【直しの1】'), version('直し', 2, '【直しの2】')], readVersionIds: ['直し-v1'] })] })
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
  const cardHeading = () => within(screen.getByRole('article', { name: '栄養指導の記録' })).getByRole('heading', { level: 2 })
  const versionPath = (n: number) => `/api/records/直し/versions/直し-v${n}`

  it.each([
    ['［第1版を見る］', '第1版を見る', 1, '訂正済み（第2版に置き換え）第1版（前の版。今の版ではありません）'],
    ['［第2版を見る］', '第2版を見る', 2, '訂正あり（未読）第2版'],
    ['［今の版に戻る］', '今の版に戻る', 2, '訂正あり（未読）第2版'],
  ])('HZ-104 %s：中身を待つ間から札の見出しにあり、見出しで、どの版に替わったかが分かる。中身が届いても動かない', async (_name, name, n, heading) => {
    const w = reading()
    await openAsDoctor(w)
    if (n === 2) await pressByKey('第1版を見る')
    const slow = deferred()
    w.on = (c) => (c.path === versionPath(n) ? slow.promise : undefined)
    await pressByKey(name)
    await seen('記録の内容を読み込んでいます')
    expect(document.activeElement).toBe(cardHeading())
    expect(squash(cardHeading().textContent)).toBe(heading)
    await slow.resolve(json(versionJson(w, w.records[0]!, w.records[0]!.versions[n - 1]!)))
    await seen(`S欄【直しの${n}】`)
    expect(document.activeElement).toBe(cardHeading())
    expect(squash(cardHeading().textContent)).toBe(heading)
  })

  it('［内容を読み直す］：待つ間も、また読めなくても、読めた後も、札の見出しにある', async () => {
    const w = reading()
    let fails = true
    w.on = (c) => (fails && c.path === versionPath(2) ? json({ status: 500 }, 500) : undefined)
    await openAsDoctor(w)
    await pressByKey('内容を読み直す')
    expect(button('内容を読み直す')).not.toBeNull()
    expect(document.activeElement).toBe(cardHeading())
    fails = false
    await pressByKey('内容を読み直す')
    await seen('S欄【直しの2】')
    expect(document.activeElement).toBe(cardHeading())
  })

  it.each([
    ['そのまま待つ', false],
    ['待つ間に［未読の一覧に戻る］へ移った', true],
  ])('［記録を読み直す］（%s）：また読めなければボタンに残り、読めたら札の見出しへ移る。別の所へ移っていたら動かさない', async (_name, moves) => {
    const w = reading()
    w.on = (c) => (c.path === '/api/records/直し/versions' ? json({ status: 500 }, 500) : undefined)
    await openAsDoctor(w)
    await pressByKey('記録を読み直す')
    expect(document.activeElement).toBe(button('記録を読み直す'))
    const slow = deferred()
    w.on = (c) => (c.path === '/api/records/直し/versions' ? slow.promise : undefined)
    await pressByKey('記録を読み直す')
    if (moves) act(() => button('未読の一覧に戻る')!.focus())
    await slow.resolve(json(versionsJson(w, w.records[0]!)))
    await seen('S欄【直しの2】')
    expect(document.activeElement).toBe(moves ? button('未読の一覧に戻る') : cardHeading())
  })

  it('HZ-007［記録を読み直す］で別の患者の内容が届いた：中身を出さず、その知らせへ移る', async () => {
    const w = reading()
    w.on = (c) => (c.path === '/api/records/直し/versions' ? json({ status: 500 }, 500) : undefined)
    await openAsDoctor(w)
    w.on = (c) => (c.path === '/api/records/直し/versions' ? json({ ...versionsJson(w, w.records[0]!), patientId: 'p-2' }) : undefined)
    await pressByKey('記録を読み直す')
    await seen('開いている患者と違う内容が届きました。')
    expect(document.activeElement).not.toBe(document.body)
    expect(squash(document.activeElement!.textContent)).toContain('開いている患者と違う内容が届きました。')
  })

  it.each([
    ['そのまま待つ', false],
    ['待つ間に［未読の一覧に戻る］へ移った', true],
  ])('［依頼を読み直す］（%s）：また読めなければボタンに残り、読めたら「あなたの依頼」の見出しへ移る。別の所へ移っていたら動かさない', async (_name, moves) => {
    const w = reading()
    const path = '/api/nutrition-requests/甲'
    w.on = (c) => (c.path === path ? json({ status: 500 }, 500) : undefined)
    await openAsDoctor(w)
    await pressByKey('依頼を読み直す')
    expect(document.activeElement).toBe(button('依頼を読み直す'))
    const slow = deferred()
    w.on = (c) => (c.path === path ? slow.promise : undefined)
    await pressByKey('依頼を読み直す')
    if (moves) act(() => button('未読の一覧に戻る')!.focus())
    await slow.resolve(json(requestJson(w, w.requests[0]!)))
    await seen('目的甲')
    expect(document.activeElement).toBe(moves ? button('未読の一覧に戻る') : screen.getByRole('heading', { level: 2, name: /^あなたの依頼/ }))
  })

  it('［取消した内容を見る］は押しても消えないので、フォーカスはボタンに残る', async () => {
    const w = reading()
    w.records[0]!.voiding = voidedNow()
    await openAsDoctor(w)
    await pressByKey('取消した内容を見る')
    await seen('S欄【直しの2】')
    expect(document.activeElement).toBe(button('取消した内容を閉じる'))
  })

  it.each([
    ['依頼', '依頼を読み込めませんでした', '/api/nutrition-requests/甲', /^依頼/],
    ['身長・体重', '身長・体重を読み込めませんでした', '/api/record-history/p-1', /^身長・体重と検査の値/],
    ['検査の値', '検査の値を読み込めませんでした', '/api/patients/p-1/lab-results', /^身長・体重と検査の値/],
    ['前回の栄養指導', '前回の栄養指導を読み込めませんでした', '/api/record-history/p-1', /^前回の栄養指導/],
  ])('同じ形：記録を書く画面の左の段の［読み直す］（%s）：読めたら、その段の見出しへ移る', async (_name, failed, path, heading) => {
    const w = oneDraft()
    let fails = true
    w.on = (c) => (fails && c.path === path ? json({ status: 500 }, 500) : undefined)
    serve(w)
    await openByNav(p1)
    await seen(failed)
    fails = false
    const left = within(screen.getByRole('region', { name: '参照' }))
    const notice = left.getAllByRole('alert').find((n) => squash(n.textContent).includes(squash(failed)))!
    await pressFocused(within(notice).getByRole('button', { name: '読み直す' }))
    await waitFor(() => expect(page()).not.toContain(squash(failed)))
    expect(document.activeElement).toBe(left.getByRole('heading', { name: heading }))
  })
})
