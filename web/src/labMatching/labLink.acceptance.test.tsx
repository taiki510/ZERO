// 検査結果を患者に結び付ける画面 LM2 と窓 LC1（#713、リスクA。docs/specs/lab-results-import.md 13.2・13.6・13.7）の受入テスト。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。架空のデータだけを使う。
// 取り違えの場面：P1 と P1' は氏名も読みも同じで、生年月日と患者IDだけが違う。
import { cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import App from '../App'
import * as kit from './testkit.test'
import {
  birthField, birthOf, button, choose, chooseReviewer, clerk, compared, confirmButton, deferred, expectFocusKept, isDetail, isLink, isPreview, json, kanaField, link, linkDialog, linkHeading, linkReasonField, lost, main,
  navText, noDialog, noOrderRadio, numberField, numberOf, openLink, openList, order1, order2, orderP1, orderRadio, p1, p1b, p3, pick, press, pressLink, previewBody, problem, report, reviewerField, screenText, search,
  searchAndChoose, seen, serve, settle, show, squeeze, toLinkDialog, unlink, versionOf, world, writeReason, type Call, type Json, type Report, type Who, type World,
} from './testkit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const mixedOf = (w: World) => w.reports.find((r) => r.reportId === 'r-mixed')!
const cleanOf = (w: World) => w.reports.find((r) => r.reportId === 'r-clean')!
const links = (calls: Call[]) => calls.filter(isLink)
const bodies = (calls: Call[]) => links(calls).map((c) => c.body!)
const sendLink = () => press('結び付ける', linkDialog())
const noOrderText = '指示を選ばずに結び付ける'
/** 混じった報告を開き、P1' を選んで窓 LC1 まで進む。 */
async function dialogFor(w: World, reason?: string) {
  const { calls } = show(w)
  await openLink(mixedOf(w))
  await toLinkDialog(reason)
  return { w, calls }
}

describe('REQ-602・HZ-521・HZ-001：患者を探す（結果の側から始め、自動で選ばない）', () => {
  it('結果のカナと生年月日を入れて始めるが、押すまで探さない。患者IDの欄には入れない', async () => {
    const w = world()
    const { calls } = show(w)
    await openLink(mixedOf(w))
    await waitFor(() => expect(kanaField().value).toBe('カクウ ハルコ'))
    expect(birthField().value.replace(/\D/g, '')).toBe('19610702')
    expect(numberField().value).toBe('')
    await seen('結果のカナと生年月日を入れて始めます。消したり直したりして、広く探せます。')
    expect(calls.some((c) => c.path === '/api/patients/search')).toBe(false)
    expect(calls.some((c) => isPreview(c))).toBe(false)
    await waitFor(() => expect(document.activeElement).toBe(kanaField()))
  })

  it('1人だけ見つかっても選ばない。結果の行に、患者ID・氏名・カナ・生年月日と年齢・性別・同じ読みの印を出す', async () => {
    const w = world()
    const { calls } = show(w)
    await openLink(mixedOf(w))
    await press('探す', main())
    const row = (await within(main()).findByRole('button', { name: /この患者を選ぶ/ })).closest('tr')
    const text = squeeze(row!.textContent)
    for (const part of [numberOf(p1b), p1b.name, p1b.nameKana, birthOf(p1b), '65歳', '女', '同じ読みの患者あり']) expect(text).toContain(squeeze(part))
    expect(calls.some((c) => isPreview(c))).toBe(false)
    await seen('患者を選ぶと、検査の指示を選べます。')
    expect(confirmButton().disabled).toBe(true)
  })

  it('カナがない報告では、生年月日だけを入れて始める', async () => {
    const r = report('r-nokana', 'K-NOKANA-1', { ...kit.fileOf(p3), nameKana: '' })
    show(world({ reports: [r] }))
    await openLink(r)
    await waitFor(() => expect(birthField().value.replace(/\D/g, '')).toBe('19820121'))
    expect(kanaField().value).toBe('')
  })

  it('見つからないときは、条件と、当院の患者の結果でなければ結び付けずに問い合わせることを出す', async () => {
    const w = world()
    show(w)
    await openLink(mixedOf(w))
    await search('ソンザイシナイ', '19610702')
    await seen('該当する患者はいません')
    await seen('当院の患者の結果でなければ、結び付けずに検査会社に問い合わせてください。')
  })
})

describe('REQ-602・HZ-521：結果の側と選んだ患者を、同じ並びで比べる', () => {
  it("患者IDと指示の番号だけが違う P1'：違う欄を名指しし、カナや生年月日が同じでも別の人のことがあると書く。氏名は「同じ」と言わない", async () => {
    const w = world()
    show(w)
    await openLink(mixedOf(w))
    await searchAndChoose(p1b)
    const [, file, zero, mark] = compared('患者ID')
    expect(file).toMatch(/^0*101$/)
    expect(zero).toBe(numberOf(p1b))
    expect(mark).toContain('違う')
    expect(compared('氏名')).toEqual(['氏名', '架空春子', '架空春子', '目で比べてください'])
    expect(compared('カナ')[3]).toBe('同じ')
    expect(compared('生年月日')[1]).toContain(birthOf(p1b))
    expect(compared('生年月日')[2]).toContain(birthOf(p1b))
    expect(compared('生年月日')[2]).toContain('65歳')
    expect(compared('生年月日')[3]).toBe('同じ')
    expect(compared('性別')).toEqual(['性別', '女', '女', '同じ'])
    await pick(orderRadio(order1))
    await seen('違う欄があります：患者ID、指示の番号。')
    await seen('カナや生年月日が同じでも、患者IDが違えば別の人の結果のことがあります。')
  })

  it('印はサーバーの値をそのまま出す：画面で見て同じに見える値でも「違う」、違って見える値でも「同じ」', async () => {
    const w = world()
    w.on = (c) => {
      if (!isPreview(c)) return undefined
      return json({ ...previewBody(w, mixedOf(w), p1b), differences: { patientNumber: false, birthDate: true, sex: true, kana: true } })
    }
    show(w)
    await openLink(mixedOf(w))
    await searchAndChoose(p1b)
    expect(compared('患者ID')[3]).toBe('同じ')
    for (const label of ['生年月日', '性別', 'カナ']) expect(compared(label)[3]).toContain('違う')
  })

  it('ファイルに患者IDがなければ「比べていない」と出し、同じと読ませない。性別の不明は「違う」のまま出す', async () => {
    const r = report('r-u', 'K-U-1', { ...kit.fileOf(p3), patientNumber: null, sex: 'U' })
    show(world({ reports: [r] }))
    await openLink(r)
    await searchAndChoose(p3)
    expect(compared('患者ID')[3]).toBe('比べていない（ファイルに書かれていない）')
    expect(compared('性別')[1]).toBe('不明')
    expect(compared('性別')[3]).toContain('違う')
  })

  it('指示を1つも選ばれた状態にせず（ファイルの番号と同じ指示でも）、指示ごとにサーバーの印を出す。並びはサーバーの順', async () => {
    const r = report('r-same', 'K-SAME-1', { ...kit.fileOf(p1b), orderRef: order1.labOrderId })
    show(world({ reports: [r] }))
    await openLink(r)
    await searchAndChoose(p1b)
    const radios = within(main()).getAllByRole<HTMLInputElement>('radio').filter((x) => /の指示|指示を選ばずに/.test(squeeze(x.closest('label')?.textContent ?? x.getAttribute('aria-label'))))
    expect(radios).toHaveLength(3)
    expect(radios.some((x) => x.checked)).toBe(false)
    expect(radios.map((x) => x === orderRadio(order1) || x === orderRadio(order2) || x === noOrderRadio())).toEqual([true, true, true])
    expect(radios[0]).toBe(orderRadio(order1))
    const text = squeeze(main().textContent)
    expect(text).toContain('ファイルの指示の番号と同じ')
    expect(text).toContain('指示の番号が違う')
    expect(text).toContain('採取日がこの指示より前') // 12/22 の指示に、12/21 採取の検体（HZ-525）
    for (const part of ['架空一郎', 'HbA1c', '架空二郎', '尿酸']) expect(text).toContain(part)
    await seen('検査の指示を選ぶか、「指示を選ばずに結び付ける」を選んでください。')
    expect(confirmButton().disabled).toBe(true)
  })

  it('結び付けられる指示がなければ、そう書いて「指示を選ばずに結び付ける」だけを出す', async () => {
    const w = world({ orders: [] })
    show(w)
    await openLink(cleanOf(w))
    await searchAndChoose(p3)
    await seen('結び付けられる検査の指示はありません。')
    expect(noOrderRadio().checked).toBe(false)
  })
})

describe('REQ-602：理由と確認する医師がそろうまで進めない', () => {
  it.each([
    ['患者IDが違う', () => report('r-x', 'K-X-1', { ...kit.fileOf(p1b), patientNumber: '999' }), order1],
    ['選んだ指示の番号が違う', () => report('r-x', 'K-X-1', { ...kit.fileOf(p1b), orderRef: order2.labOrderId }, { collectedOn: '2026-12-22' }), order1],
    ['採取日が指示より前（HZ-525）', () => report('r-x', 'K-X-1', kit.fileOf(p1b)), order2],
    ['生年月日が違う', () => report('r-x', 'K-X-1', { ...kit.fileOf(p1b), birthDate: '1961-07-03' }), order1],
  ] as const)('%s：理由を入れるまで窓を開けず、入れれば開ける。理由の例文・候補は出さない', async (_n, make, order) => {
    const r = make()
    const { calls } = show(world({ reports: [r] }))
    await openLink(r)
    await searchAndChoose(p1b)
    await pick(orderRadio(order))
    expect(within(main()).queryByRole('textbox', { name: /違いがあっても結び付ける理由/ })).not.toBeNull()
    expect(linkReasonField()!.placeholder).toBe('')
    await seen('違いがあるので、理由を入れてください。')
    expect(confirmButton().disabled).toBe(true)
    await writeReason('　 ')
    expect(confirmButton().disabled).toBe(true)
    await writeReason('検査会社に電話で確かめた')
    expect(confirmButton().disabled).toBe(false)
    expect(links(calls)).toHaveLength(0)
  })

  it('違いがなければ理由の欄を出さず、窓に「比べた欄に違いはありません。」と、比べていない欄を出す', async () => {
    const r = report('r-ok', 'K-OK-1', { ...kit.fileOf(p3), patientNumber: null, orderRef: kit.order3.labOrderId }, { collectedOn: '2026-12-16' })
    show(world({ reports: [r] }))
    await openLink(r)
    await searchAndChoose(p3)
    await pick(orderRadio(kit.order3))
    expect(linkReasonField()).toBeNull()
    await press('内容を確かめて結び付ける', main())
    const text = squeeze(linkDialog().textContent)
    expect(text).toContain('比べた欄に違いはありません。')
    expect(text).toContain('比べていない欄：患者ID')
  })

  it('指示を選ばないときは、確認する医師を選ぶまで進めない（既定の医師を置かない）。指示を選んだときは医師の欄を出さない', async () => {
    const w = world()
    const { calls } = show(w)
    await openLink(cleanOf(w))
    await searchAndChoose(p3)
    await pick(orderRadio(kit.order3))
    expect(reviewerField()).toBeNull()
    await pick(noOrderRadio())
    await waitFor(() => expect(reviewerField()).not.toBeNull())
    expect(reviewerField()!.value).toBe('')
    await seen('確認する医師を選んでください。')
    expect(confirmButton().disabled).toBe(true)
    await chooseReviewer(kit.doctor2)
    await press('内容を確かめて結び付ける', main())
    const text = squeeze(linkDialog().textContent)
    expect(text).toContain(noOrderText)
    expect(text).toContain('確認する医師（架空二郎）の「未確認の結果」に出ます')
    await sendLink()
    const [body] = bodies(calls)
    expect(body!.reviewerStaffId).toBe('d-2')
    expect(body!.labOrderId ?? null).toBeNull()
  })

  it('医師の候補を読めないときは、もう一度読み込めるようにし、選べたことにしない', async () => {
    let fail = true
    const w = world()
    w.on = (c) => (c.path === '/api/reception/options' && fail ? problem(500, 'x') : undefined)
    show(w)
    await openLink(cleanOf(w))
    await searchAndChoose(p3)
    await pick(noOrderRadio())
    await seen('医師を読み込めませんでした。')
    expect(confirmButton().disabled).toBe(true)
    fail = false
    await press('もう一度読み込む', main())
    await chooseReviewer(kit.doctor)
    expect(confirmButton().disabled).toBe(false)
  })
})

describe('REQ-602・HZ-521・LI-V5（窓に出したものだけを送る）', () => {
  it('窓に患者・検査・指示・違う欄の両側の値・理由を出し、最初のフォーカスは［やめる］。送るパスと本文は窓に出したものと同じ', async () => {
    const { w, calls } = await dialogFor(world(), '検査会社に電話で確かめた')
    const d = linkDialog()
    const text = squeeze(d.textContent)
    for (const part of [p1b.name, p1b.nameKana, numberOf(p1b), birthOf(p1b), '65歳', '女', '同じ読みの患者あり', 'K-20261221-0052', '架空検査センター', '2026/12/21', 'HbA1c', '確認する医師（架空一郎）の「未確認の結果」に出ます', '理由を付けて取り消せます', '検査会社に電話で確かめた', '6f1c2a90-4d1e-4b7e-9a51-0c2d7e3b8f10'])
      expect(text).toContain(squeeze(part))
    expect(text).toMatch(/患者ID0*101.*0000102/) // 違う欄は両側の値
    expect(document.activeElement).toBe(button('やめる', d))
    expect(links(calls)).toHaveLength(0)
    await sendLink()
    const [sent] = links(calls)
    expect(sent!.path).toBe('/api/lab-reports/r-mixed/links')
    const { requestId, reviewerStaffId, sameSpecimenUnlinkIds, ...rest } = sent!.body!
    expect(sameSpecimenUnlinkIds ?? []).toEqual([]) // 窓に出した別の報告の取消（#1133）はない。省いても空の並びでもよい（7.5）
    expect(String(requestId)).toMatch(/^[0-9a-f-]{36}$/)
    expect(reviewerStaffId ?? null).toBeNull() // 指示を選んだときは送らない（送ると 400）
    expect(rest).toEqual({ patientId: 'p-2', expectedDemographicsVersionId: versionOf(w, p1b), labOrderId: order1.labOrderId, expectedLinkNo: 1, reason: '検査会社に電話で確かめた' })
  })

  it('指示を選ぶと、その指示が「結果あり」になり「本日の検査あり」に出なくなることを窓に書く（HZ-525・HZ-526。PR #1091 臨床安全 R7）', async () => {
    await dialogFor(world())
    const text = squeeze(linkDialog().textContent)
    expect(text).toMatch(/「結果あり」/)
    expect(text).toMatch(/「本日の検査あり」/)
  })

  it('前に取り消した結び付けがあれば、番号はその次を送る', async () => {
    const w = world()
    mixedOf(w).links.push(link(p1, { linkNo: 1, unlink: unlink() }), link(p1, { linkNo: 2, unlink: unlink() }))
    const { calls } = await dialogFor(w)
    await sendLink()
    expect(bodies(calls)[0]!.expectedLinkNo).toBe(3)
  })

  it('完了したら一覧に戻り、患者・確認する医師と［この結び付けを開く］を出す。行は消え、件数が減り、次の行を自動で選ばず、フォーカスを残す（LI-V12・LI-V13 の画面の側）', async () => {
    const { calls } = await dialogFor(world())
    await sendLink()
    await screen.findByRole('heading', { name: /^照合できなかった結果/, level: 1 })
    await seen('架空 春子（患者ID 0000102）に結び付けました。確認する医師：架空 一郎')
    noDialog()
    await waitFor(() => expect(kit.rows()).toHaveLength(3))
    await waitFor(() => expect(navText()).toContain('（3件。緊急の印1件）'))
    const b = within(main()).queryByRole<HTMLButtonElement>('button', { name: '患者を選んで結び付ける' })
    expect(b === null || b.disabled).toBe(true)
    await expectFocusKept()
    expect(links(calls)).toHaveLength(1)
    await press('この結び付けを開く', main())
    await kit.reportHeading()
    await seen('K-20261221-0052')
  })

  it('二度押しでも1回だけ送り、送っている間は［やめる］でも閉じない・中身を変えられない', async () => {
    const wait = deferred()
    const { calls } = await dialogFor(world({ on: (c) => (isLink(c) ? wait.promise : undefined) }))
    const b = button('結び付ける', linkDialog())
    fireEvent.click(b)
    fireEvent.click(b)
    await settle()
    expect(links(calls)).toHaveLength(1)
    expect(within(linkDialog()).queryAllByRole('textbox').every((x) => (x as HTMLTextAreaElement).readOnly || (x as HTMLTextAreaElement).disabled)).toBe(true)
    await wait.resolve(json({ reportId: 'r-mixed', linkNo: 1, patientId: 'p-2', identityDiffer: true, differingFields: [] }, 201))
  })

  it('［やめる］なら何も送らず、選んだ患者・指示・理由を残し、フォーカスは窓を開いたボタンに戻る', async () => {
    const { calls } = await dialogFor(world(), '確かめた理由')
    await press('やめる', linkDialog())
    noDialog()
    expect(links(calls)).toHaveLength(0)
    expect(orderRadio(order1).checked).toBe(true)
    expect(linkReasonField()!.value).toBe('確かめた理由')
    await waitFor(() => expect(document.activeElement).toBe(confirmButton()))
  })
})

describe('REQ-602・HZ-006・HZ-007・LI-V5：患者を選び直す・遅れて届いた応答', () => {
  it("(b) P1 で理由・指示を入れてから選び直すと、押した時点で前の患者の列・印・指示・医師・理由が消え、P1' を選んでも戻らない", async () => {
    const w = world()
    const { calls } = show(w)
    await openLink(mixedOf(w))
    await searchAndChoose(p1)
    await pick(noOrderRadio())
    await chooseReviewer(kit.doctor2)
    await writeReason('P1 について書いた理由')
    await press('患者を選び直す', main())
    expect(screenText()).not.toContain('P1について書いた理由')
    expect(within(main()).queryAllByRole('table').some((t) => t.textContent.includes('比べた結果'))).toBe(false) // 前の患者の列と印（検索の結果の行は残ってよい）
    expect(screenText()).not.toMatch(/違う欄があります/)
    expect(within(main()).queryByRole('radio', { name: /指示を選ばずに結び付ける/ })).toBeNull()
    expect(confirmButton().disabled).toBe(true)
    await searchAndChoose(p1b)
    expect(noOrderRadio().checked).toBe(false)
    await pick(orderRadio(order1))
    expect(linkReasonField()!.value).toBe('')
    expect(within(main()).queryByRole('radio', { name: /2026\/12\/20.*の指示/ })).toBeNull() // P1 の指示
    await pick(noOrderRadio())
    await waitFor(() => expect(reviewerField()).not.toBeNull())
    expect(reviewerField()!.value).toBe('')
    expect(links(calls)).toHaveLength(0)
  })

  const late: [string, (w: World) => Response][] = [
    ['成功', (w) => json(previewBody(w, mixedOf(w), p1))],
    ['404', () => problem(404, 'not-found')],
    ['403', () => problem(403, 'access-reason-required', { accessReasonPatients: [{ patientId: 'p-1', linkNos: [] }] })],
    ['500', () => problem(500, 'x')],
  ]
  it.each(late)("(a) P1 の並べを待つ間に P1' を選び、その後に P1 の応答（%s）が届いても、P1' の並べのまま送る", async (_n, reply) => {
    const wait = deferred()
    const w = world()
    w.on = (c) => (isPreview(c, p1) ? wait.promise : undefined)
    const { calls } = show(w)
    await openLink(mixedOf(w))
    await searchAndChoose(p1)
    await seen('選んだ患者の情報を読み込んでいます…')
    expect(confirmButton().disabled).toBe(true)
    await press('患者を選び直す', main())
    await searchAndChoose(p1b)
    await waitFor(() => expect(compared('患者ID')[2]).toBe(numberOf(p1b)))
    await wait.resolve(reply(w))
    noDialog()
    expect(compared('患者ID')[2]).toBe(numberOf(p1b))
    expect(compared('生年月日')[2]).toContain(birthOf(p1b))
    expect(screenText()).not.toMatch(/開けません|読み込めませんでした/)
    await pick(orderRadio(order1))
    await writeReason('確かめた')
    await press('内容を確かめて結び付ける', main())
    expect(squeeze(linkDialog().textContent)).toContain(birthOf(p1b))
    await sendLink()
    expect(bodies(calls)[0]).toMatchObject({ patientId: 'p-2', expectedDemographicsVersionId: versionOf(w, p1b), labOrderId: order1.labOrderId })
  })

  it("(a) P1' の並べがまだ来ない間に P1 の応答が届いても、P1 を選んだ患者として出さない", async () => {
    const [first, second] = [deferred(), deferred()]
    const w = world()
    w.on = (c) => (isPreview(c, p1) ? first.promise : isPreview(c, p1b) ? second.promise : undefined)
    show(w)
    await openLink(mixedOf(w))
    await searchAndChoose(p1)
    await press('患者を選び直す', main())
    await searchAndChoose(p1b)
    await first.resolve(json(previewBody(w, mixedOf(w), p1)))
    expect(within(main()).queryByRole('radio', { name: /の指示/ })).toBeNull()
    expect(confirmButton().disabled).toBe(true)
    await second.resolve(json(previewBody(w, mixedOf(w), p1b)))
    await waitFor(() => expect(compared('患者ID')[2]).toBe(numberOf(p1b)))
  })

  it.each([
    ['patientId が違う', (w: World) => previewBody(w, mixedOf(w), p1)],
    ['reportId が違う', (w: World) => ({ ...previewBody(w, mixedOf(w), p1b), reportId: 'r-clean' })],
  ])('並べの応答の %s なら使わない', async (_n, make) => {
    const w = world()
    w.on = (c) => (isPreview(c) ? json(make(w)) : undefined)
    const { calls } = show(w)
    await openLink(mixedOf(w))
    await searchAndChoose(p1b)
    await settle(60)
    expect(confirmButton().disabled).toBe(true)
    expect(within(main()).queryByRole('radio', { name: /の指示/ })).toBeNull()
    expect(links(calls)).toHaveLength(0)
  })

  it.each(['X の応答の前', 'X の応答の後'])('(d) 報告 Y を開いて一覧に戻り X を開いた後、遅れた Y の 7.7 が %s に届いても、検索の欄・ファイルの側・送り先は X のまま', async (when) => {
    const [y, x] = [deferred(), deferred()]
    const w = world()
    const [X, Y] = [mixedOf(w), cleanOf(w)]
    w.on = (c) => (isDetail(c, Y.reportId) ? y.promise : isDetail(c, X.reportId) ? x.promise : undefined)
    const { calls } = show(w)
    await openList()
    await pressLink(Y)
    await linkHeading()
    await press('一覧に戻る', main())
    await pressLink(X)
    await linkHeading()
    const answers = [() => y.resolve(json(kit.detailBody(Y, false))), () => x.resolve(json(kit.detailBody(X, false)))]
    if (when === 'X の応答の後') answers.reverse()
    await answers[0]!()
    if (when === 'X の応答の前') expect(screenText()).not.toMatch(/フユミ|冬美|K-20261216-0019/)
    await answers[1]!()
    await waitFor(() => expect(kanaField().value).toBe('カクウ ハルコ'))
    expect(birthField().value.replace(/\D/g, '')).toBe('19610702')
    expect(screenText()).not.toMatch(/フユミ|冬美|K-20261216-0019/)
    await toLinkDialog()
    expect(squeeze(linkDialog().textContent)).toContain('K-20261221-0052')
    await sendLink()
    expect(links(calls).map((c) => c.path)).toEqual(['/api/lab-reports/r-mixed/links'])
  })
})

/** App を通し、ロックして同じ職員が解く。 */
async function lockAndUnlock() {
  await press('ロック', screen.getByRole('banner'))
  const lock = await screen.findByRole('dialog', { name: '画面ロック' })
  expect(screenText()).not.toMatch(/春子|0000102|K-2026/)
  fireEvent.change(within(lock).getByLabelText('パスワード'), { target: { value: 'dummy' } })
  fireEvent.change(within(lock).getByLabelText('ワンタイムコード'), { target: { value: '123456' } })
  await press('再認証', lock)
  await screen.findByRole('navigation', { name: '業務の行き先' })
}
function showApp(w: World) {
  const on = w.on
  w.on = (c, next) => {
    if (c.path === '/api/auth/session' || c.path === '/api/auth/login') return json(clerk)
    if (c.path.startsWith('/api/auth/')) return new Response(null, { status: 204 })
    return on?.(c, next)
  }
  serve(w)
  render(<App />)
}

// 補助の試験：ロックで画面を作り直す今の枠では、遅れた 7.5 の応答を捨てる守りがなくても通る（守りを外して確かめた）。枠の作りが変わったときに効く。
describe('REQ-602・LI-V5（e のうち結び付け）・13.2 の10：ロックの後に届いた結び付けの応答', () => {
  it.each([
    ['成功', () => json({ reportId: 'r-mixed', linkNo: 1, patientId: 'p-2', identityDiffer: true, differingFields: [] }, 201)],
    ['409', () => problem(409, 'lab-report-already-linked')],
  ])('%s が、解いた後に開いた別の報告の画面に当たらない。前の報告・患者・理由も残らない', async (_n, reply) => {
    const wait = deferred()
    const w = world()
    w.on = (c) => (isLink(c) ? wait.promise : undefined)
    showApp(w)
    await screen.findByRole('navigation', { name: '業務の行き先' })
    await openLink(mixedOf(w))
    await toLinkDialog('ロックの前の理由')
    await sendLink()
    await lockAndUnlock()
    expect(screenText()).not.toContain('ロックの前の理由')
    await openLink(cleanOf(w))
    await waitFor(() => expect(kanaField().value).toBe('カクウ フユミ'))
    await wait.resolve(reply())
    await linkHeading() // 一覧へ移されない
    expect(kanaField().value).toBe('カクウ フユミ')
    expect(screenText()).not.toMatch(/に結び付けました|先に結び付けています|0000102/)
    noDialog()
  })
})

describe('REQ-602・HZ-006：帯2の患者を残さない（LI-V6 のうち、開いた患者から入る場合。保存していない入力の確かめは通し試験にもない）', () => {
  it('P1 を開いたまま一覧を見ている間は閉じず、結び付けの画面に入ると「患者を開いていません」になる', async () => {
    const w = world()
    show(w, clerk, { patientId: 'p-1', accessReason: null })
    await waitFor(() => expect(kit.banner().textContent).toContain(p1.name))
    await openList()
    expect(kit.banner().textContent).toContain(p1.name)
    await pressLink(mixedOf(w))
    await linkHeading()
    await waitFor(() => expect(kit.banner().textContent).toContain('患者を開いていません'))
    expect(kit.banner().textContent).not.toContain(p1.name)
  })
})

describe('REQ-602・LI-V10：断られたときの文と、次の状態', () => {
  const fail = (status: number, type: string, extra: Json = {}, before?: (w: World) => void) => {
    let first = true
    const w = world()
    w.on = (c) => {
      if (!isLink(c) || !first) return undefined
      first = false
      before?.(w)
      return problem(status, type, extra)
    }
    return w
  }

  it('409 patient-demographics-changed：結び付けていないと書き、新しい並べに替え、次は新しい版を送る', async () => {
    const w = fail(409, 'patient-demographics-changed', {}, (x) => {
      x.versions = { 'p-2': 2 }
      x.patients[1] = { ...p1b, birthDate: '1961-07-20' }
    })
    const { calls } = await dialogFor(w)
    await sendLink()
    await seen('比べている間に、選んだ患者の基本情報が変わりました。結び付けていません。新しい情報を並べ直したので、もう一度比べてください。')
    noDialog()
    await waitFor(() => expect(compared('生年月日')[2]).toContain('1961/07/20'))
    expect(compared('生年月日')[3]).toContain('違う')
    await pick(orderRadio(order1))
    if (linkReasonField()!.value === '') await writeReason('確かめ直した')
    await press('内容を確かめて結び付ける', main())
    await sendLink()
    expect(bodies(calls)[1]!.expectedDemographicsVersionId).toBe('ver-p-2-2')
  })

  it('409 lab-order-not-current：結び付けていないと書き、指示の選びを外し、並べを読み直す', async () => {
    const w = fail(409, 'lab-order-not-current', {}, (x) => {
      x.orders = x.orders.filter((o) => o !== order1)
    })
    await dialogFor(w)
    await sendLink()
    await seen('選んだ検査の指示が、取り消されたか訂正されました。結び付けていません。指示を選び直してください。')
    noDialog()
    await waitFor(() => expect(within(main()).queryByRole('radio', { name: /2026\/12\/21.*の指示/ })).toBeNull())
    expect(within(main()).getAllByRole<HTMLInputElement>('radio').filter((x) => x.checked && /指示/.test(squeeze(x.closest('label')?.textContent)))).toHaveLength(0)
    expect(confirmButton().disabled).toBe(true)
  })

  it.each(['lab-report-already-linked', 'lab-report-link-conflict'])('409 %s：先に結び付けた職員・時刻・患者・確認する医師を出し、選んだ患者と違えばそのことも書く（臨床安全 R8）', async (type) => {
    const w = fail(409, type, {}, (x) => mixedOf(x).links.push(link(p1, { reviewer: kit.doctor2 })))
    await dialogFor(w)
    await sendLink()
    await seen('架空 美咲が先に結び付けています')
    const text = screenText()
    expect(text).toContain('15:24')
    expect(text).toContain(numberOf(p1))
    expect(text).toContain('いまの操作では記録していません。')
    expect(text).toContain('架空二郎')
    expect(text).toMatch(/選んだ患者（患者ID0000102架空春子）ではありません/)
    noDialog()
    expect(button('一覧に戻る', main())).toBeTruthy()
    expect(button('報告を開く', main())).toBeTruthy()
    await expectFocusKept()
  })

  it('409 lab-report-already-linked で、先に結び付けたのが自分なら「あなたが先に結び付けています」', async () => {
    const w = fail(409, 'lab-report-already-linked', {}, (x) => mixedOf(x).links.push(link(p1b, { linkedBy: kit.me })))
    await dialogFor(w)
    await sendLink()
    await seen('あなたが先に結び付けています')
    expect(screenText()).not.toContain('架空花子が先に')
  })

  it('409 lab-report-link-conflict で、今は結び付いていなければ、先に変わったと書く', async () => {
    const w = fail(409, 'lab-report-link-conflict', {}, (x) => mixedOf(x).links.push(link(p1, { unlink: unlink() })))
    await dialogFor(w)
    await sendLink()
    await seen('この結果の結び付けが、先に変わりました。いまの操作では記録していません。もう一度比べてください。')
  })

  it('409 lab-result-context-mismatch：結び付けていないと書き、患者の選びを消す', async () => {
    await dialogFor(fail(409, 'lab-result-context-mismatch'))
    await sendLink()
    await seen('選んだ患者と検査の指示の患者が違うため、結び付けていません。患者を選び直してください。')
    noDialog()
    expect(confirmButton().disabled).toBe(true)
    expect(within(main()).queryByRole('radio', { name: /の指示/ })).toBeNull()
  })

  it.each([
    ['link-reason-required', '理由を入れてください。'],
    ['reviewer-required', '確認する医師を選んでください。'],
    ['reviewer-not-physician', 'この職員は、今は確認する医師に選べません（医師でないか、今はログインできません）。別の医師を選んでください。選べる医師がいなければ、管理者に伝えてください。'],
    ['reviewer-not-allowed', '指示を選んだときは、確認する医師は指示した医師になります。'],
  ])('400 %s：窓を閉じ「%s」を出す。入れた理由は残し、直して送るときは新しい requestId', async (type, text) => {
    const { calls } = await dialogFor(fail(400, type), '入れた理由')
    await sendLink()
    await seen(text)
    noDialog()
    expect(linkReasonField()!.value).toBe('入れた理由')
    await press('内容を確かめて結び付ける', main())
    await sendLink()
    expect(bodies(calls)[1]!.requestId).not.toBe(bodies(calls)[0]!.requestId)
  })

  it('400 errors.reason（使えない文字）：理由が原因だと分かり、結び付けたとも、確かめられないとも出さない（コード R4）', async () => {
    const w = world()
    w.on = (c) => (isLink(c) ? json({ title: 'x', status: 400, errors: { reason: ['理由を500文字以内で入れてください'] } }, 400) : undefined)
    await dialogFor(w)
    await sendLink()
    await waitFor(() => expect(screen.getAllByRole('alert').some((x) => x.textContent.includes('理由'))).toBe(true))
    expect(screenText()).not.toMatch(/に結び付けました|確かめられませんでした/)
  })

  it('404：この患者か結果を開けないと出す', async () => {
    await dialogFor(fail(404, 'not-found'))
    await sendLink()
    await seen('この患者か結果を開けません。一覧に戻ってください。')
  })

  it('並べの 403 access-reason-required：理由の窓を出し、選んだ理由を付けて同じ患者の並べを読み直す', async () => {
    const w = world()
    w.on = (c) => (isPreview(c) && c.query.get('accessReason') === null ? problem(403, 'access-reason-required', { accessReasonPatients: [{ patientId: 'p-2', linkNos: [] }] }) : undefined)
    const { calls } = show(w)
    await openLink(mixedOf(w))
    await searchAndChoose(p1b)
    const d = await screen.findByRole('dialog', { name: /理由/ })
    fireEvent.click(within(d).getByRole('radio', { name: '結果の確認と連絡' }))
    await press('開く', d)
    await waitFor(() => expect(compared('患者ID')[2]).toBe(numberOf(p1b)))
    const read = calls.filter((c) => isPreview(c)).at(-1)!
    expect(read.query.get('accessReason')).toBe('result_followup')
    expect(read.query.get('patientId')).toBe('p-2')
  })
})

describe('REQ-602・HZ-521・LI-V10：結び付けられたか分からないとき', () => {
  const SENDAGAIN = '結び付けられたか、確かめられませんでした。もう一度［結び付ける］を押してください。同じ操作として送るので、二重には記録されません。'
  /** 1回目の結び付けの応答だけを失う。recorded：サーバーには記録される。 */
  function losing(recorded: boolean, then?: (nth: number, next: () => Response) => Response | undefined, status?: number) {
    let n = 0
    const w = world()
    w.on = (c, next) => {
      if (!isLink(c)) return undefined
      n++
      if (n === 1) {
        if (recorded) next()
        return status === undefined ? lost() : problem(status, 'x')
      }
      return then?.(n, next)
    }
    return w
  }

  it.each([['応答がない', undefined], ['503', 503]] as const)('%s：窓を開いたまま送り直しを促し、できていないと言い切らない。送り直しは同じ requestId・同じ中身で、記録済みなら完了になる', async (_n, status) => {
    const w = losing(true, undefined, status)
    const { calls } = await dialogFor(w)
    await sendLink()
    await seen(SENDAGAIN)
    expect(screenText()).not.toContain('結び付けていません')
    await sendLink()
    await seen('架空 春子（患者ID 0000102）に結び付けました。確認する医師：架空 一郎')
    const [a, b] = bodies(calls)
    expect(b).toEqual(a)
    expect(mixedOf(w).links).toHaveLength(1)
  })

  it('(a) やめる → まだ結び付いていない：時刻を付けて「後から記録されることがあります」と出し、読み直して記録されていれば今の患者を出す（HZ-521）', async () => {
    const w = losing(false)
    await dialogFor(w)
    await sendLink()
    await seen(SENDAGAIN)
    await press('やめる', linkDialog())
    noDialog()
    await waitFor(() => expect(screenText()).toMatch(/\d\d:\d\dの時点では、どの患者にも結び付いていません。送った操作が、後から記録されることがあります。患者を間違えて送ったときは、少し待ってから読み直して確かめてください。/))
    await expectFocusKept()
    await press('今の状態を読み直す', main())
    expect(screenText()).toContain('後から記録されることがあります')
    mixedOf(w).links.push(link(p1b, { linkedBy: kit.me }))
    await press('今の状態を読み直す', main())
    await seen('この結果は、患者ID 0000102　架空 春子（1961/07/02）に結び付いています。あなたが15:24に結び付けました。確認する医師：架空 一郎')
    expect(screenText()).not.toContain('ではありません。この結果は')
    expect(screenText()).not.toContain('後から記録されることがあります')
  })

  it.each(['［やめる］', '送り直し'])('(b) 別の職員が別の患者に結び付けていたら、%s の後に、今の患者・職員・時刻と「選んだ患者ではありません」を出す', async (how) => {
    const w = losing(false)
    await dialogFor(w)
    await sendLink()
    await seen(SENDAGAIN)
    mixedOf(w).links.push(link(p1))
    await press(how === '送り直し' ? '結び付ける' : 'やめる', linkDialog())
    await waitFor(() => expect(screenText()).toMatch(/選んだ患者（患者ID0000102架空春子）ではありません/))
    const text = screenText()
    for (const part of [numberOf(p1), '架空美咲', '15:24', '架空一郎', ...(how === '送り直し' ? [] : [birthOf(p1)])]) expect(text).toContain(part) // 409 の文（13.7）は生年月日を持たない
    expect(text).not.toContain('に結び付けました。確認する医師：架空一郎［') // 自分の操作の完了にしない
    noDialog()
  })

  it('(c) やめて確認する医師を変えて開き直すと、新しい requestId で送る。最初の要求が記録済みなら、記録された医師を出す', async () => {
    let n = 0
    const w = world()
    w.on = (c) => {
      if (!isLink(c) || ++n > 1) return undefined
      return lost()
    }
    const { calls } = show(w)
    await openLink(cleanOf(w))
    await searchAndChoose(p3)
    await pick(noOrderRadio())
    await chooseReviewer(kit.doctor)
    await press('内容を確かめて結び付ける', main())
    await sendLink()
    await seen(SENDAGAIN)
    await press('やめる', linkDialog())
    await seen('後から記録されることがあります')
    await chooseReviewer(kit.doctor2)
    await press('内容を確かめて結び付ける', main())
    cleanOf(w).links.push(link(p3, { linkedBy: kit.me, reviewer: kit.doctor })) // 最初の要求が、いま記録された
    await sendLink()
    const [a, b] = bodies(calls)
    expect(b!.requestId).not.toBe(a!.requestId)
    expect(b!.reviewerStaffId).toBe('d-2')
    await seen('あなたが先に結び付けています')
    expect(screenText()).toMatch(/確認する医師：?架空一郎/)
    expect(screenText()).not.toContain('に結び付けました。確認する医師：架空二郎')
  })

  it('(d) 409 request-id-reused：「結び付けていません」と書かず、前の操作が記録済みであることと今の状態を出す', async () => {
    const w = world()
    w.on = (c) => {
      if (!isLink(c)) return undefined
      mixedOf(w).links.push(link(p1b, { linkedBy: kit.me }))
      return problem(409, 'request-id-reused')
    }
    await dialogFor(w)
    await sendLink()
    await seen('前に送った操作が、先に記録されています。いまの内容では記録していません。')
    await seen('この結果は、患者ID 0000102　架空 春子（1961/07/02）に結び付いています。')
    expect(screenText()).not.toContain('結び付けていません')
    noDialog()
  })

  it.each([403, 404])('(e) 送り直しが %i なら、最初の操作が記録されたか確かめられなかったことを先に出す', async (status) => {
    await dialogFor(losing(true, () => problem(status, 'x')))
    await sendLink()
    await seen(SENDAGAIN)
    await sendLink()
    await seen('最初に送った操作が記録されたか、確かめられませんでした。')
  })

  it('送り直しが成功しても、その間に取り消されていれば完了と出さず、今の状態を出す', async () => {
    const w = losing(true, (_n, next) => {
      const r = next()
      mixedOf(w).links[0]!.unlink = unlink()
      return r
    })
    await dialogFor(w)
    await sendLink()
    await seen(SENDAGAIN)
    await sendLink()
    await waitFor(() => expect(screenText()).toContain('どの患者にも結び付いていません'))
    expect(screenText()).not.toContain('に結び付けました。')
  })

  it('閉じた後に今の状態を読めなければ、確かめられなかったことと、記録されていることがあると出す', async () => {
    const w = losing(true)
    const { calls } = await dialogFor(w)
    await sendLink()
    await seen(SENDAGAIN)
    const on = w.on
    w.on = (c, next) => (isDetail(c, 'r-mixed') ? problem(500, 'x') : on?.(c, next))
    await press('やめる', linkDialog())
    await seen('いまの状態を確かめられませんでした。送った操作が、記録されていることがあります。')
    expect(button('今の状態を読み直す', main())).toBeTruthy()
    expect(links(calls)).toHaveLength(1)
  })

  it('閉じた後の読みが 403 access-reason-required なら、「確かめられませんでした」で終えず、理由の窓を出して今の状態を出す（コード R2）', async () => {
    const w = losing(true)
    await dialogFor(w)
    await sendLink()
    await seen(SENDAGAIN)
    const on = w.on
    w.on = (c, next) => (isDetail(c, 'r-mixed') && c.query.get('accessReason') === null ? problem(403, 'access-reason-required', { accessReasonPatients: [{ patientId: 'p-2', linkNos: [1] }] }) : on?.(c, next))
    await press('やめる', linkDialog())
    const d = await screen.findByRole('dialog', { name: /理由/ })
    fireEvent.click(within(d).getByRole('radio', { name: 'その他' }))
    await press('開く', d)
    await seen('に結び付いています。あなたが15:24に結び付けました。')
  })
})

describe('HZ-540・lab-results-review.md 13.12：検体の取り違えの疑いのある報告を結び付けるとき', () => {
  it('患者・検体の情報が違う訂正が届いていれば、結び付けの画面と窓の両方に注意を出す。ほかの理由の訂正では出さない', async () => {
    const text = '患者・検体の情報が違う訂正が届いています。検体の取り違えの疑いがあります。'
    const w = world()
    mixedOf(w).blocked = 'identity-changed'
    show(w)
    await openLink(mixedOf(w))
    await seen(text)
    await toLinkDialog()
    expect(squeeze(linkDialog().textContent)).toContain(text)
    cleanup()
    const w2 = world()
    mixedOf(w2).blocked = 'date-regressed'
    show(w2)
    await openLink(mixedOf(w2))
    expect(screenText()).not.toContain(text)
  })
})

// ---------- 順番を変えても成り立つか（design-and-verification.md 3.5） ----------

describe('HZ-006・HZ-007・HZ-521：操作の順番を入れ替えても、窓に出した患者・報告・指示だけが送られる', () => {
  /** 種を固定した乱数（mulberry32）。 */
  function random(seed: number) {
    let a = seed
    return (n: number) => {
      a = (a + 0x6d2b79f5) | 0
      let t = Math.imul(a ^ (a >>> 15), 1 | a)
      t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
      return ((t ^ (t >>> 14)) >>> 0) % n
    }
  }

  it.each([713, 7131, 71320])('種 %i：報告を開く・患者を選ぶ・選び直す・遅れた応答・理由・やめる・送るを混ぜる', async (seed) => {
    const rnd = random(seed)
    const steps: string[] = []
    const held: { call: Call; reply: () => Response; wait: ReturnType<typeof deferred> }[] = []
    const w = world()
    // 採取日を X と変える：同じだと、片方の取消がもう片方の「同じ検体かもしれない」取消（#1133）になり、知らせにもう片方の受付番号が正しく出る（その場面は sameSpecimen.acceptance.test.tsx）
    const [X, Y] = [mixedOf(w), report('r-same', 'K-SAME-2', kit.fileOf(p1b), { collectedOn: '2026-12-22' })]
    w.reports.push(Y)
    let holding = true
    // 並べと報告の詳細は、3回に1回、後で返す（どれも今の患者・報告の応答のまま。古くなった後に届く）。送った後の読み直しは止めない。
    w.on = (c, next) => {
      if (!holding || !(isPreview(c) || isDetail(c, X.reportId) || isDetail(c, Y.reportId)) || rnd(3) > 0) return undefined
      const body = next()
      const wait = deferred()
      held.push({ call: c, reply: () => body, wait })
      return wait.promise
    }
    const { calls } = show(w)
    await openList()
    let current: Report | null = null
    let reasonFor: string | null = null
    const people: Who[] = [p1, p1b]
    const check = () => {
      const because = `種 ${seed}、操作：${steps.join(' → ')}`
      const d = screen.queryByRole('dialog', { name: '検査結果を患者に結び付ける' })
      if (current === null) return because
      const others = [X, Y].filter((r) => r !== current)
      for (const o of others) expect(screenText(), because).not.toContain(o.accessionNo)
      if (d !== null) expect(squeeze(d.textContent), because).toContain(current.accessionNo)
      const field = linkReasonField()
      if (field !== null && field.value !== '') expect(field.value, because).toBe(reasonFor)
      return because
    }
    for (let i = 0; i < 40; i++) {
      const d = screen.queryByRole('dialog', { name: '検査結果を患者に結び付ける' })
      if (d !== null) {
        const text = squeeze(d.textContent)
        const shown = people.filter((p) => text.includes(birthOf(p)) && text.includes(numberOf(p)))
        const because = check()
        // P1' の報告を P1 に結び付ける窓には、違う欄として P1' の生年月日も出る。患者IDと生年月日の組で見分ける
        expect(shown, because).toHaveLength(1)
        const before = links(calls).length
        if (rnd(3) === 0) {
          steps.push('やめる')
          await press('やめる', d)
        } else {
          steps.push('送る')
          holding = false
          await press('結び付ける', d)
          const sent = links(calls).slice(before)
          expect(sent, because).toHaveLength(1)
          expect(sent[0]!.path, because).toBe(`/api/lab-reports/${current!.reportId}/links`)
          expect(sent[0]!.body!.patientId, because).toBe(shown[0]!.patientId)
          expect(sent[0]!.body!.expectedDemographicsVersionId, because).toBe(versionOf(w, shown[0]!))
          const order = w.orders.find((o) => o.labOrderId === sent[0]!.body!.labOrderId)
          if (order !== undefined) expect(order.who.patientId, because).toBe(shown[0]!.patientId)
          if (sent[0]!.body!.reason != null) expect(sent[0]!.body!.reason, because).toBe(reasonFor)
          // 結び付いた報告は、次の回のために未結び付けに戻す（応答の後に、別の職員が取り消したことにする）
          const made = current!.links.at(-1)
          expect(made?.who.patientId, because).toBe(shown[0]!.patientId)
          for (const r of [X, Y]) for (const l of r.links) l.unlink ??= unlink()
          await screen.findByRole('heading', { name: /^照合できなかった結果/, level: 1 })
          await press('一覧を読み直す', main())
          holding = true
          current = null
          reasonFor = null
        }
        continue
      }
      if (current === null) {
        current = rnd(2) === 0 ? X : Y
        steps.push(`${current.reportId} を開く`)
        await pressLink(current)
        await linkHeading()
        reasonFor = null
        check()
        continue
      }
      const op = rnd(6)
      if (op === 0) {
        steps.push('一覧に戻る')
        await press('一覧に戻る', main())
        await screen.findByRole('heading', { name: /^照合できなかった結果/, level: 1 })
        current = null
      } else if (op === 1 && held.length > 0) {
        const h = held.splice(rnd(held.length), 1)[0]!
        steps.push(`遅れた応答（${isPreview(h.call) ? `並べ ${h.call.query.get('patientId')}` : h.call.path.split('/')[3]}）`)
        await h.wait.resolve(h.reply())
      } else {
        // 患者を選ぶ・選び直す → 指示 → 理由 → 窓
        const who = people[rnd(2)]!
        const again = within(main()).queryByRole('button', { name: '患者を選び直す' })
        steps.push(`${who.patientId} を選ぶ`)
        if (again !== null) {
          fireEvent.click(again)
          await settle()
          reasonFor = null
        }
        if (within(main()).queryByRole('button', { name: '探す' }) === null) continue
        await search(who.nameKana)
        await choose(who)
        check()
        const orders = [order1, order2, orderP1].filter((o) => o.who.patientId === who.patientId)
        const o = orders[rnd(orders.length)]!
        const radio = within(main()).queryByRole('radio', { name: new RegExp(`${birthOf({ birthDate: o.serviceDate })}.*の指示`) })
        if (radio === null) continue // 並べがまだ来ていない
        await pick(radio)
        if (linkReasonField() !== null) {
          reasonFor = `${current.reportId} を ${who.patientId} にする理由 ${i}`
          await writeReason(reasonFor)
        }
        if (rnd(4) > 0) {
          steps.push('窓を開く')
          await press('内容を確かめて結び付ける', main())
        }
      }
      check()
    }
    expect(links(calls).length, `種 ${seed}：1回も送らなかった（${steps.join(' → ')}）`).toBeGreaterThan(0)
  })
})
