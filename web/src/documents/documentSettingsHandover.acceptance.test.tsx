// #550 の E2c（管理者の設定：文書の渡し方・療養計画書の見直しの月数。リスクA。REQ-332・333）の実装前の受入テスト。qa が書いた。設計は docs/specs/documents.md 7.3・12節・20.12。
// 防ぐ誤り：渡し方がなくなって交付を記録できない（HZ-592）、名前を変えて過去の交付の表示の意味が変わる、既定の月数を治療の目安と読む（HZ-594、ADR-0007）、ほかの管理者の変更を見ずに上書きする、
// 結果が分からないのに「保存した」と読む。仮に決めた点は documentSettingsKit.test.tsx の頭の注と、このファイルの補助関数にある。
import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import { callsTo, once, problem, reply } from '../questionnaires/testkit.test'
import {
  area, asAdmin, box, focusKept, has, methodLine, methodPatch, methodPost, methodsGet, offline, open, press, pressAfterLooking, processedOnly, readOnlyAdmin, retryName, reviewPut, says, serveSettings, settingsGet, settle, squeeze, templateLine, tryPress, type, unsaid,
  usual, usualMethods, writes, type DocServer, type Review,
} from './documentSettingsKit.test'

const methods = () => area('渡し方')
const patches = (server: DocServer) => callsTo(server, 'PATCH', methodPatch)
const posts = (server: DocServer) => callsTo(server, 'POST', methodPost)
/** 確かめの窓を置く作りなら、進む（20.12 は、渡し方の確かめの窓を決めていない）。 */
const pass = async (name: RegExp) => {
  const dialog = screen.queryByRole('dialog')
  if (dialog !== null) press(dialog, name)
  await settle()
}
const reread = async (where: HTMLElement) => tryPress(where, /^(読み直す|もう一度読み込む)$/)

describe('渡し方（20.12・7.3）', () => {
  it('HZ-592（画面の分だけ。サーバーが断ることは Issue550HandoverTests）：窓口で手渡しに［使わない］を出さない。ほかは［使わない］、使わないものは［また使う］', async () => {
    const server = await open()
    await methodLine('窓口で手渡し')
    expect(has(await methodLine('窓口で手渡し'), '使わない')).toBe(false)
    for (const label of ['郵送', 'その他']) expect(has(await methodLine(label), '使わない'), label).toBe(true)
    expect(has(await methodLine('架空の訪問で手渡し'), 'また使う')).toBe(true)
    expect(has(await methodLine('架空の訪問で手渡し'), '使わない')).toBe(false)
    expect(writes(server)).toEqual([])
  })

  it('名前を変える欄を出さない（変えると、過去の交付の記録の「渡し方」の意味が変わる）。一覧の中に、書ける欄は足す欄だけ', async () => {
    await open()
    for (const m of usualMethods()) expect(within(await methodLine(m.label)).queryAllByRole('textbox'), m.label).toEqual([])
    expect(has(methods(), /名前を(変える|直す)|^直す$|^変える$/)).toBe(false)
  })

  it('［使わない］［また使う］は、その渡し方の active だけを送る。2度押しでも1回だけで、フォーカスが失われない', async () => {
    const server = await open()
    const button = within(await methodLine('郵送')).getByRole('button', { name: '使わない' })
    fireEvent.click(button)
    fireEvent.click(button)
    await pass(/使わない/)
    await waitFor(async () => expect(has(await methodLine('郵送'), 'また使う')).toBe(true))
    expect(patches(server).map((c) => [c.path, c.body])).toEqual([['/api/document-handover-methods/h-mail', { active: false }]])
    await focusKept()
    press(await methodLine('郵送'), 'また使う')
    await waitFor(async () => expect(has(await methodLine('郵送'), '使わない')).toBe(true))
    expect(patches(server)).toHaveLength(2)
    expect(patches(server)[1]!.body).toEqual({ active: true })
    expect(server.methods).toEqual(usualMethods())
    await focusKept()
  })

  it.each([['サーバーでは済んでいた', true], ['届いていなかった', false]])('応答が届かない（%s）：変わったと言い切らず、読み直した後の一覧が、サーバーの今の状態と合う', async (_, arrived) => {
    const server = await open()
    once(server, 'PATCH', methodPatch, arrived ? processedOnly(server) : offline)
    press(await methodLine('郵送'), '使わない')
    await pass(/使わない/)
    await waitFor(() => expect(patches(server)).toHaveLength(1))
    await settle()
    if (!arrived) unsaid('使わないようにしました')
    await reread(methods())
    await waitFor(async () => expect(has(await methodLine('郵送'), 'また使う')).toBe(arrived))
    expect(patches(server)).toHaveLength(1)
  })

  it('足す：名前を入れて足すと1つ増え、すぐに使える。2度押しでも1つ', async () => {
    const server = await open()
    await methodLine('郵送')
    type(methods(), '渡し方の名前', '架空の施設へ届ける')
    const button = within(methods()).getByRole('button', { name: '渡し方を足す' })
    fireEvent.click(button)
    fireEvent.click(button)
    await methodLine('架空の施設へ届ける')
    await settle(150)
    expect(server.methods.filter((m) => m.label === '架空の施設へ届ける').map((m) => m.active)).toEqual([true])
    expect(posts(server)).toHaveLength(1)
    expect(has(await methodLine('架空の施設へ届ける'), '使わない')).toBe(true)
    await focusKept()
  })

  // 今のサーバーは同じ名前を断らないので、画面が止める（同じ名前が2つ並ぶと、どちらで渡したかを後から数え分けられない）
  it.each([['空', ''], ['空白だけ', '　'], ['61字', 'あ'.repeat(61)], ['使っている名前と同じ', '郵送'], ['前後の空白だけが違う', ' 郵送　']])('足す：名前が正しくない（%s）ときは、増やさない', async (_, name) => {
    const server = await open()
    await methodLine('郵送')
    type(methods(), '渡し方の名前', name)
    await tryPress(methods(), '渡し方を足す')
    expect(server.methods).toEqual(usualMethods())
    expect(box(methods(), '渡し方の名前').value).toBe(name)
  })

  it.each([['サーバーでは済んでいた', true], ['届いていなかった', false]])('足す：応答が届かない（%s）：言い切らず、［もう一度…］は同じ requestId・同じ中身。渡し方は1つ', async (_, arrived) => {
    const server = await open()
    await methodLine('郵送')
    type(methods(), '渡し方の名前', '架空の施設へ届ける')
    once(server, 'POST', methodPost, arrived ? processedOnly(server) : offline)
    press(methods(), '渡し方を足す')
    await within(methods()).findByRole('button', { name: retryName })
    for (const text of ['を足しました', '足していません', '足せませんでした']) unsaid(text)
    await pressAfterLooking(methods, retryName)
    await waitFor(() => expect(posts(server)).toHaveLength(2))
    await methodLine('架空の施設へ届ける')
    expect(posts(server)[1]!.body).toEqual(posts(server)[0]!.body)
    expect(server.methods.filter((m) => m.label === '架空の施設へ届ける')).toHaveLength(1)
  })

  it('読めない：「渡し方がない」と読ませず、変える操作も出さない。様式の区画はそのまま使える', async () => {
    const server = serveSettings()
    once(server, 'GET', methodsGet, () => problem(500, 'internal-error'))
    await open(server)
    await says(methods, '読み込めませんでした')
    for (const name of ['使わない', 'また使う', '渡し方を足す']) expect(has(methods(), name), name).toBe(false)
    expect(has(await templateLine(usual()[0]!.name), '直す')).toBe(true)
    await reread(methods())
    await methodLine('郵送')
  })

  it('読むだけの権限（settings.read だけ）には、変える操作を出さない。変える操作が 403 なら、権限がないことを書き、セッションを問い直す', async () => {
    await open(serveSettings(), readOnlyAdmin)
    await methodLine('郵送')
    for (const name of ['使わない', 'また使う', '渡し方を足す']) expect(has(methods(), name), name).toBe(false)
    cleanup()
    const onForbidden = vi.fn()
    const server = await open(serveSettings(), asAdmin, { onForbidden })
    once(server, 'PATCH', methodPatch, () => problem(403, 'forbidden'))
    press(await methodLine('郵送'), '使わない')
    await pass(/使わない/)
    await waitFor(() => expect(squeeze(document.body.textContent)).toContain('権限'))
    await waitFor(() => expect(onForbidden).toHaveBeenCalled())
    expect(has(await methodLine('郵送'), 'また使う')).toBe(false)
  })
})

// ---- 見直しの月数 ----

const label = '療養計画書の見直しの目安（月）'
const review = () => area('療養計画書の見直しの目安')
const puts = (server: DocServer) => callsTo(server, 'PUT', reviewPut)
const months = () => box(review(), label)
const stored = (value: number, revision = 1): Review => ({ value, source: 'stored', revision })
/** 保存のボタンから、確かめの窓があれば窓の［保存する］まで（T6）。 */
async function submit(): Promise<void> {
  press(review(), /保存する$/)
  const dialog = screen.queryByRole('dialog')
  if (dialog !== null) press(dialog, '保存する')
}
async function saveMonths(value: string, reason = '架空の理由'): Promise<void> {
  type(review(), label, value)
  type(review(), '変える理由', reason)
  await submit()
}
/** 押せない・押しても送らない、のどちらでもよい場面。 */
async function tryMonths(value: string, reason = '架空の理由'): Promise<void> {
  type(review(), label, value)
  type(review(), '変える理由', reason)
  await tryPress(review(), /保存する$/)
  const dialog = screen.queryByRole('dialog')
  if (dialog !== null) await tryPress(dialog, '保存する')
}
const reviewReady = () => waitFor(() => months())

describe('療養計画書の見直しの月数（20.12・12節）', () => {
  it('HZ-594（設定の画面の分だけ）：決めていなければ空で、空の意味を書き、月数の例・勧める数を出さない', async () => {
    await open()
    await reviewReady()
    expect(months().value).toBe('')
    expect(months().placeholder).toBe('')
    await says(review, '療養計画書の見直しの目安（月）。空なら強調しません。')
    const text = squeeze(review().textContent).replace(/1[〜～]24/g, '').replace(/500/g, '') // 入れられる範囲と、理由の字数
    expect(text).not.toMatch(/[0-9０-９]/)
    expect(text).not.toMatch(/例：|おすすめ|推奨|標準/)
  })

  it('月数を入れて保存する：入れた値・今の版の番号・理由を1回だけ送る。続けて保存すると、新しい版の番号で送る', async () => {
    const server = await open()
    await reviewReady()
    await saveMonths('4')
    await waitFor(() => expect(server.review).toEqual(stored(4)))
    await says(review, '保存しました')
    await focusKept()
    expect(puts(server).map((c) => c.body)).toEqual([expect.objectContaining({ value: 4, expectedRevision: 0, reason: '架空の理由' })])
    await settle(1200)
    await saveMonths('６') // 全角でも同じ値
    await waitFor(() => expect(server.review).toEqual(stored(6, 2)))
    expect(puts(server)[1]!.body).toMatchObject({ value: 6, expectedRevision: 1 })
  })

  it('空にして保存する：0 でも null でもなく「決めない」（useDefault）を送り、強調をやめる', async () => {
    const server = await open(serveSettings(usual(), usualMethods(), stored(4)))
    await reviewReady()
    expect(months().value).toBe('4')
    await saveMonths('')
    await waitFor(() => expect(server.review).toEqual({ value: null, source: 'default', revision: 2 }))
    expect(puts(server)[0]!.body).toMatchObject({ useDefault: true, expectedRevision: 1 })
    expect(puts(server)[0]!.body.value ?? null).toBeNull()
    expect(months().value).toBe('')
  })

  it.each(['0', '25', '-1', '1.5', '4か月'])('範囲の外・整数でない（%s）：送らないか断られて、設定は変わらず、入力が残る', async (value) => {
    const server = await open()
    await reviewReady()
    await tryMonths(value)
    expect(server.review).toEqual({ value: null, source: 'default', revision: 0 })
    unsaid('保存しました')
    expect(months().value).toBe(value)
  })

  it.each([['空', ''], ['空白だけ', '　'], ['501字', 'あ'.repeat(501)]])('理由が正しくない（%s）：設定は変わらない', async (_, reason) => {
    const server = await open()
    await reviewReady()
    await tryMonths('4', reason)
    expect(server.review.revision).toBe(0)
    unsaid('保存しました')
    expect(months().value).toBe('4')
  })

  it('別の管理者が先に変えていた（409）：入力を残し、今の値を見せ、自動では送り直さない。見た後の保存は、今の版の番号で送る', async () => {
    const server = await open(serveSettings(usual(), usualMethods(), stored(4)))
    await reviewReady()
    Object.assign(server.review, stored(12, 2))
    await saveMonths('6')
    await says(review, '先に')
    await waitFor(() => expect(squeeze(review().textContent)).toMatch(/12/))
    expect(months().value).toBe('6')
    unsaid('保存しました')
    await settle(150)
    expect(puts(server)).toHaveLength(1)
    await settle(1200)
    await submit()
    await waitFor(() => expect(server.review).toEqual(stored(6, 3)))
    expect(puts(server)[1]!.body).toMatchObject({ value: 6, expectedRevision: 2 })
  })

  it.each([['サーバーでは済んでいた', true], ['届いていなかった', false]])('応答が届かない（%s）：届く前は言い切らず、最後は設定が入れた値になり、変更は1回だけ残る', async (_, arrived) => {
    const server = await open()
    await reviewReady()
    once(server, 'PUT', reviewPut, arrived ? processedOnly(server) : offline)
    await saveMonths('4')
    await waitFor(() => expect(squeeze(document.body.textContent)).toMatch(/確かめられ/))
    if (!arrived) unsaid('保存しました')
    for (const text of ['保存していません', '保存できませんでした']) unsaid(text)
    // もう一度の保存は、窓の中でも、区画の中でもよい
    await settle(1200)
    const dialog = screen.queryByRole('dialog')
    if (server.review.revision === 0) press(dialog ?? review(), /保存する$/)
    else await tryPress(dialog ?? review(), /保存する$/)
    await settle()
    const again = screen.queryByRole('dialog')
    if (again !== null && server.review.revision === 0) press(again, '保存する')
    await waitFor(() => expect(server.review).toEqual(stored(4)))
  })

  it('保存した値が読めない（failSafe）：「決めていない」と同じに見せず、読めないことを書く', async () => {
    await open(serveSettings(usual(), usualMethods(), { value: null, source: 'failSafe', revision: 3 }))
    await reviewReady()
    await waitFor(() => expect(squeeze(review().textContent)).toMatch(/読めない|読めません/))
  })

  it('設定を読めない：空の欄を出して「決めていない」と読ませない。読めるまで保存できない', async () => {
    const server = serveSettings(usual(), usualMethods(), stored(4))
    once(server, 'GET', settingsGet, () => reply({ title: 'x', status: 500 }, 500))
    await open(server)
    await says(review, '読み込めませんでした')
    const input = within(review()).queryByRole<HTMLInputElement>('textbox', { name: new RegExp(`^${label}`) })
    expect(input === null || input.disabled || input.readOnly).toBe(true)
    await tryPress(review(), /保存する$/)
    expect(puts(server)).toEqual([])
    await reread(review())
    await waitFor(() => expect(months().value).toBe('4'))
  })

  it('読むだけの権限（settings.read だけ）：今の値は見えるが、変えられない。保存が 403 なら、入力を残してセッションを問い直す', async () => {
    await open(serveSettings(usual(), usualMethods(), stored(7)), readOnlyAdmin)
    await waitFor(() => expect(squeeze(review().textContent) + [...review().querySelectorAll('input')].map((i) => i.value).join('')).toContain('7'))
    expect(has(review(), /保存する$/)).toBe(false)
    cleanup()
    const onForbidden = vi.fn()
    const server = await open(serveSettings(), asAdmin, { onForbidden })
    await reviewReady()
    once(server, 'PUT', reviewPut, () => reply({ title: 'x', status: 403 }, 403))
    await saveMonths('4')
    await waitFor(() => expect(onForbidden).toHaveBeenCalled())
    await waitFor(() => expect(squeeze(document.body.textContent)).toContain('権限'))
    expect(months().value).toBe('4')
    unsaid('保存しました')
  })
})
