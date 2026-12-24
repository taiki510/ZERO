// #713 の実装者の試験：受入テストの実装前の確かめ（PR #1113 の臨床安全）が「実装のPRで足してほしい」とした6つの場面と、レビューの申し送り。
// 架空の患者・報告と偽の API は、受入テストの部品（testkit.test.tsx）をそのまま使う。
import { cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import App from '../App'
import * as kit from './testkit.test'
import {
  banner, birthOf, choose, clerk, deferred, isDetail, isLink, isUnlink, json, linkDialog, linkHeading, main, mixedReport, nav, noDialog, numberOf, nurse, openByAccession, openLink, openList, openReport, p1, p1b, p3, press,
  problem, report, reportHeading, rows, screenText, search, seen, serve, settle, show, squeeze, toLinkDialog, toUnlinkDialog, unlinkDialog, world, type Call, type World,
} from './testkit.test'

configure({ asyncUtilTimeout: 3000 })
vi.setConfig({ testTimeout: 20000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const mixedOf = (w: World) => w.reports.find((r) => r.reportId === 'r-mixed')!
const unlinks = (calls: Call[]) => calls.filter(isUnlink)

/** 画面 App を通す（ロックとログインの口つき）。 */
function showApp(w: World) {
  const on = w.on
  w.on = (c, next) => {
    if (c.path === '/api/auth/session' || c.path === '/api/auth/login') return json(clerk)
    if (c.path.startsWith('/api/auth/')) return new Response(null, { status: 204 })
    return on?.(c, next)
  }
  const calls = serve(w)
  render(<App />)
  return calls
}
async function lockAndUnlock() {
  await press('ロック', screen.getByRole('banner'))
  const lock = await screen.findByRole('dialog', { name: '画面ロック' })
  fireEvent.change(within(lock).getByLabelText('パスワード'), { target: { value: 'dummy' } })
  fireEvent.change(within(lock).getByLabelText('ワンタイムコード'), { target: { value: '123456' } })
  await press('再認証', lock)
  await screen.findByRole('navigation', { name: '業務の行き先' })
}

describe('REQ-602・HZ-006・LI-V6：保存していない入力があるまま、結び付け・報告の画面に入る（申し送り1）', () => {
  const recorder = { ...clerk, permissions: [...clerk.permissions, 'insurance.record', 'insurance.record.view'] }
  it.each([
    ['結び付け（LM2）', '患者を選んで結び付ける', linkHeading],
    ['報告（LM3）', '報告を開く', reportHeading],
  ] as const)('%s：保険の入力の途中は、一覧までは黙って移れるが、入るときに確かめ、残るを選べば患者も入力も残る', async (_n, enter, heading) => {
    const w = world()
    w.on = (c) => (c.path === '/api/patients/p-1/insurances' ? json({ patientId: 'p-1', insurances: [] }) : undefined)
    show(w, recorder, { patientId: 'p-1', accessReason: null })
    fireEvent.click(await screen.findByRole('button', { name: '主保険を記録する' }))
    fireEvent.change(within(main()).getByRole('textbox', { name: /^保険者番号/ }), { target: { value: '06000003' } })
    await openList()
    noDialog() // 一覧では患者を閉じないので、確かめない
    fireEvent.click(kit.rowOf(mixedOf(w).accessionNo))
    await press(enter, main())
    const ask = await screen.findByRole('dialog', { name: '画面を移る前に確かめてください' })
    expect(ask.textContent).toContain(p1.name)
    await press('この画面に残る', ask)
    expect(banner().textContent).toContain(p1.name)
    fireEvent.click(within(nav()).getByRole('button', { name: '基本情報' }))
    await waitFor(() => expect(within(main()).getByRole<HTMLInputElement>('textbox', { name: /^保険者番号/ }).value).toBe('06000003'))

    await openList()
    fireEvent.click(kit.rowOf(mixedOf(w).accessionNo))
    await press(enter, main())
    await press('入力を捨てて移る', await screen.findByRole('dialog', { name: '画面を移る前に確かめてください' }))
    await heading()
    expect(banner().textContent).toContain('患者を開いていません')
  })
})

describe('REQ-602・HZ-007・LI-V5：同じ画面を作り直した後に届いた取消の応答（申し送り2）', () => {
  it.each([
    ['成功', () => json({ reportId: 'r-x', linkNo: 1 })],
    ['409', () => problem(409, 'already-unlinked')],
  ])('ロックを解いて別の報告を開いた後の%sを、今の報告に当てない', async (_n, reply) => {
    const x = report('r-x', 'K-X-0001', kit.fileOf(p3), { links: [kit.link(p3)] })
    const y = report('r-y', 'K-Y-0002', kit.fileOf(p3), { links: [kit.link(p3)] })
    const wait = deferred()
    const w = world({ reports: [x, y], on: (c) => (isUnlink(c) ? wait.promise : undefined) })
    showApp(w)
    await screen.findByRole('navigation', { name: '業務の行き先' })
    await openReport(x)
    await toUnlinkDialog('前の理由')
    await press('結び付けを取り消す', unlinkDialog())
    await lockAndUnlock()
    await openReport(y)
    await seen('K-Y-0002')
    await wait.resolve(reply())
    expect(screenText()).toContain('K-Y-0002')
    expect(screenText()).not.toMatch(/K-X-0001|取り消しました|先に取り消|前の理由/)
    noDialog()
  })
})

describe('REQ-602・開く理由（申し送り3）', () => {
  it('結び付けの画面を開くときの報告の読みが 403 access-reason-required なら、理由を選ばせ、選んだ理由で読む。［やめる］なら中身を出さない', async () => {
    const w = world()
    const x = mixedOf(w)
    x.links = [kit.link(p3, { unlink: kit.unlink() })]
    w.on = (c) => (isDetail(c, x.reportId) && c.query.get('accessReason') === null ? problem(403, 'access-reason-required', { accessReasonPatients: [{ patientId: 'p-3', linkNos: [1] }] }) : undefined)
    const { calls } = show(w)
    // openLink は報告の中身が出るまで待つので、理由の窓が先に出るここでは、押すところまでを自分で行う
    const enter = async () => {
      await openList()
      fireEvent.click(kit.rowOf(x.accessionNo))
      await press('患者を選んで結び付ける', main())
    }
    await enter()
    const ask = await screen.findByRole('dialog')
    expect(squeeze(ask.textContent)).not.toMatch(/冬美|0000187/) // 理由を選ぶ前に、前の患者の名前を出さない
    await press('やめる', ask)
    await seen('開く理由を選んでいないので、検査結果の報告を開いていません。')
    expect(within(main()).queryByRole('textbox', { name: /^カナ/ })).toBeNull()
    await enter()
    const again = await screen.findByRole('dialog', { name: /理由/ })
    fireEvent.click(within(again).getByRole('radio', { name: '結果の確認と連絡' }))
    await press('開く', again)
    await waitFor(() => expect(kit.kanaField().value).toBe('カクウ ハルコ'))
    expect(calls.filter((c) => isDetail(c, x.reportId)).at(-1)!.query.get('accessReason')).toBe('result_followup')
  })
})

describe('REQ-602・LI-V10：最初の1回で断られたとき（申し送り4）', () => {
  it('結び付けの 403：窓の中に権限がないと出し、結び付けたと言わない', async () => {
    const w = world({ on: (c) => (isLink(c) ? problem(403, 'forbidden') : undefined) })
    show(w)
    await openLink(mixedOf(w))
    await toLinkDialog()
    await press('結び付ける', linkDialog())
    await waitFor(() => expect(within(linkDialog()).getByRole('alert').textContent).toContain('この操作の権限がありません'))
    expect(screenText()).not.toMatch(/に結び付けました|確かめられませんでした/)
  })
  it('取消の 403 は窓の中に権限の文、404 は「この患者か結果を開けません。一覧に戻ってください。」。どちらも、取り消したと言わない', async () => {
    let status = 403
    const x = report('r-x', 'K-X-0001', kit.fileOf(p3), { links: [kit.link(p3)] })
    const w = world({ reports: [x], on: (c) => (isUnlink(c) ? problem(status, status === 403 ? 'forbidden' : 'not-found') : undefined) })
    show(w)
    await openReport(x)
    await toUnlinkDialog('理由')
    await press('結び付けを取り消す', unlinkDialog())
    await waitFor(() => expect(within(unlinkDialog()).getByRole('alert').textContent).toContain('この操作の権限がありません'))
    status = 404
    await press('結び付けを取り消す', unlinkDialog())
    await seen('この患者か結果を開けません。一覧に戻ってください。')
    noDialog()
    expect(screenText()).not.toMatch(/取り消しました|確かめられませんでした/)
  })
})

describe('REQ-602・LI-V10：理由を直した後の送り直し', () => {
  it('取消が 400 で断られて理由を直したら、別の requestId で、直した理由を送る', async () => {
    let n = 0
    const x = report('r-x', 'K-X-0001', kit.fileOf(p3), { links: [kit.link(p3)] })
    const { calls } = show(world({ reports: [x], on: (c) => (isUnlink(c) && ++n === 1 ? json({ title: 'x', status: 400, errors: { reason: ['理由を500文字以内で入れてください'] } }, 400) : undefined) }))
    await openReport(x)
    await toUnlinkDialog('前の理由')
    await press('結び付けを取り消す', unlinkDialog())
    await waitFor(() => expect(within(unlinkDialog()).getByRole('alert').textContent).toContain('理由'))
    fireEvent.change(kit.unlinkReason(), { target: { value: '直した理由' } })
    await press('結び付けを取り消す', unlinkDialog())
    await waitFor(() => expect(unlinks(calls)).toHaveLength(2))
    const [first, second] = unlinks(calls).map((c) => c.body as { requestId: string; reason: string })
    expect(second!.reason).toBe('直した理由')
    expect(second!.requestId).not.toBe(first!.requestId)
  })
})

describe('REQ-602・HZ-010・HZ-521：患者を見分ける印（申し送り5）', () => {
  it('検索の結果の行と、選んだ後の表・窓に「同一人物の疑い」の印が出る', async () => {
    const w = world({ patients: [p1, { ...p1b, hasActiveIdentityLink: true }, p3] })
    show(w)
    await openLink(mixedOf(w))
    await search(p1b.nameKana)
    const row = (n: string) => rows().find((r) => r.textContent.includes(n))!
    expect(row(numberOf(p1b)).textContent).toContain('同一人物の疑い')
    expect(row(numberOf(p1)).textContent).not.toContain('同一人物の疑い')
    await choose(p1b)
    await waitFor(() => expect(within(main()).getByRole('region', { name: '結果の側と選んだ患者を比べる' }).textContent).toContain('同一人物の疑い'))
  })
})

describe('REQ-602・HZ-007：前に別の患者に結び付いていた報告の取消（申し送り6）', () => {
  it('窓の患者と、送る番号・患者は、今の結び付けのもの', async () => {
    const x = report('r-x', 'K-X-0001', kit.fileOf(p3), { links: [kit.link(p1, { unlink: kit.unlink() }), kit.link(p3, { linkNo: 2 })] })
    const { calls } = show(world({ reports: [x] }))
    await openReport(x)
    await toUnlinkDialog('検体の取り違え')
    const d = squeeze(unlinkDialog().textContent)
    expect(d).toContain(numberOf(p3))
    expect(d).not.toMatch(new RegExp(`${numberOf(p1)}|${birthOf(p1)}|春子`))
    await press('結び付けを取り消す', unlinkDialog())
    await waitFor(() => expect(unlinks(calls)).toHaveLength(1))
    expect(unlinks(calls)[0]!.path).toBe('/api/lab-reports/r-x/links/2/unlink')
    expect(unlinks(calls)[0]!.body).toMatchObject({ patientId: 'p-3', reason: '検体の取り違え' })
  })
})

describe('HZ-010：患者IDと生年月日をつなげて出さない', () => {
  it('報告の画面の患者の行は、患者ID・生年月日・性別の間に空白がある', async () => {
    const x = report('r-x', 'K-X-0001', kit.fileOf(p3), { links: [kit.link(p3)] })
    show(world({ reports: [x] }), nurse)
    await openList()
    await openByAccession(x)
    await reportHeading()
    await waitFor(() => expect(main().textContent).toMatch(/0000187\s+1982\/01\/21（満44歳）\s+女/))
  })
})

const orderPanel = () => within(main()).getByRole('region', { name: '検査の指示を選ぶ' })
const resultPanel = () => within(main()).getByRole('region', { name: '結果の側と選んだ患者を比べる' })
const relinkReason = () => within(main()).queryByRole<HTMLTextAreaElement>('textbox', { name: /^結び付ける理由/ })
const cancelled = 'この患者との結び付けは、前に取り消されています。'

describe('REQ-602・HZ-521・HZ-528・LI-V16：前に取り消した患者を、もう一度選ぶとき（PR #1119 の臨床安全 S1・画面 U2）', () => {
  const undone1 = kit.unlink({ reason: '理由その一', unlinkedBy: kit.me })
  const undone2 = kit.unlink({ reason: 'この患者の検体ではないと検査会社から連絡', unlinkedAt: '2026-12-22T07:05:00Z' })
  /** 識別の欄がすべて P3 と同じで、P1 と P3 の結び付けを順に取り消した報告。 */
  const returned = () => {
    const w = world()
    const r = w.reports.find((x) => x.reportId === 'r-clean')!
    r.links = [kit.link(p1, { unlink: undone1 }), kit.link(p3, { linkNo: 2, unlink: undone2 })]
    return { w, r }
  }

  it('患者を選ぶ前に、取り消した結び付けのすべてを、患者・職員・日時・理由つきで新しい順に出す', async () => {
    const { w, r } = returned()
    show(w)
    await openLink(r)
    const text = squeeze(resultPanel().textContent)
    const [newer, older] = [
      squeeze(`前に結び付けを取り消しています：患者ID ${numberOf(p3)}　${p3.name}（${birthOf(p3)}）。架空 美咲が 2026/12/22 16:05 に取り消しました。理由：この患者の検体ではないと検査会社から連絡`),
      squeeze(`前に結び付けを取り消しています：患者ID ${numberOf(p1)}　${p1.name}（${birthOf(p1)}）。あなたが 2026/12/22 15:30 に取り消しました。理由：理由その一`),
    ]
    expect(text).toContain(newer)
    expect(text).toContain(older)
    expect(text.indexOf(newer)).toBeLessThan(text.indexOf(older))
  })

  it('同じ患者を選ぶと、比べた欄に違いがなくても、指示の選びの先頭と窓に取消の事実と理由を出す。書いた理由は窓に出て、そのまま送る', async () => {
    const { w, r } = returned()
    const { calls } = show(w)
    await openLink(r)
    await kit.searchAndChoose(p3)
    const said = squeeze(`${cancelled}架空 美咲が 2026/12/22 16:05 に取り消しました。理由：この患者の検体ではないと検査会社から連絡`)
    await waitFor(() => expect(squeeze(orderPanel().textContent)).toMatch(new RegExp(`^検査の指示を選ぶ(注意)?.{0,2}${said}`)))
    expect(screenText()).not.toContain('理由その一') // 別の患者（P1）の取消を、この患者のものと読ませない
    await kit.pick(kit.orderRadio(kit.order3))
    fireEvent.change(relinkReason()!, { target: { value: '検査会社が誤りと訂正した' } })
    await press('内容を確かめて結び付ける', main())
    const d = squeeze(linkDialog().textContent)
    expect(d).toContain(said)
    expect(d).toContain('比べた欄に違いはありません。')
    expect(d).toContain('検査会社が誤りと訂正した')
    await press('結び付ける', linkDialog())
    expect(calls.filter(isLink)[0]!.body).toMatchObject({ patientId: 'p-3', expectedLinkNo: 3, reason: '検査会社が誤りと訂正した' })
  })

  it('取り消していない患者を選んだときは出さない。選び直すと、選ぶ前の知らせに戻る', async () => {
    const { w, r } = returned()
    show(w)
    await openLink(r)
    await kit.searchAndChoose(p1b)
    await waitFor(() => expect(orderPanel()).toBeTruthy())
    expect(screenText()).not.toContain(squeeze(cancelled))
    expect(screenText()).not.toMatch(/理由その一|検査会社から連絡/)
    await press('患者を選び直す', main())
    expect(squeeze(resultPanel().textContent)).toContain('理由その一')
  })

  it('指示を選ばずに結び付けるときも理由が要る。違う欄もあるときは、欄の名前と押せない理由は違いの側の文にする', async () => {
    const { w, r } = returned()
    show(w)
    await openLink(r)
    await kit.searchAndChoose(p3)
    await kit.pick(kit.noOrderRadio())
    await kit.chooseReviewer(kit.doctor)
    expect(relinkReason()).not.toBeNull()
    await seen('前に取り消した患者なので、理由を入れてください。')
    expect(kit.confirmButton().disabled).toBe(true)
    await press('患者を選び直す', main())
    await kit.searchAndChoose(p1) // 前に取り消していて、番号・カナなども違う患者
    await waitFor(() => expect(squeeze(orderPanel().textContent)).toContain('理由その一'))
    await kit.pick(kit.noOrderRadio())
    await kit.chooseReviewer(kit.doctor)
    expect(kit.linkReasonField()).not.toBeNull()
    expect(relinkReason()).toBeNull()
    await seen('違いがあるので、理由を入れてください。')
  })

  it('比べている間に別の職員が同じ患者に結び付けて取り消したら、理由なしの送信は番号の違いで止まり、読み直した後は理由が要る', async () => {
    const w = world()
    const r = w.reports.find((x) => x.reportId === 'r-clean')!
    const { calls } = show(w)
    await openLink(r)
    await kit.searchAndChoose(p3)
    await kit.pick(kit.orderRadio(kit.order3))
    expect(kit.linkReasonField()).toBeNull()
    await press('内容を確かめて結び付ける', main())
    r.links = [kit.link(p3, { unlink: undone2 })]
    await press('結び付ける', linkDialog())
    await seen('この結果の結び付けが、先に変わりました。いまの操作では記録していません。もう一度比べてください。')
    await waitFor(() => expect(squeeze(orderPanel().textContent)).toContain(squeeze(cancelled)))
    expect(relinkReason()!.value).toBe('')
    expect(kit.confirmButton().disabled).toBe(true)
    await kit.writeReason('検査会社に確かめた')
    await press('内容を確かめて結び付ける', main())
    await press('結び付ける', linkDialog())
    expect(calls.filter(isLink).map((c) => c.body)).toMatchObject([
      { expectedLinkNo: 1, reason: null },
      { expectedLinkNo: 2, reason: '検査会社に確かめた' },
    ])
  })
})

describe('REQ-602・HZ-521：結び付いている報告で、結び付ける画面を開く（13.15。PR #1119 のコード M1・画面 U1）', () => {
  it('一覧を開いている間に別の職員が結び付けた報告：探す欄を出さず、並べも読まず、今の患者と［報告を開く］を出す。押すと報告の画面が開く', async () => {
    const w = world()
    const { calls } = show(w)
    await openList()
    mixedOf(w).links = [kit.link(p1)]
    await kit.pressLink(mixedOf(w))
    await linkHeading()
    await seen(`この結果は、患者ID ${numberOf(p1)}　${p1.name}（${birthOf(p1)}）に結び付いています。架空 美咲が 2026/12/22 15:24 に結び付けました。`)
    expect(within(main()).queryByRole('button', { name: '探す' })).toBeNull()
    expect(within(main()).queryByRole('textbox')).toBeNull()
    expect(kit.confirmButton().disabled).toBe(true)
    await waitFor(() => expect(within(main()).getByRole('region', { name: 'いまの結び付け' }).contains(document.activeElement)).toBe(true))
    await press('報告を開く', main())
    await reportHeading()
    await seen(mixedOf(w).accessionNo)
    expect(calls.filter((c) => kit.isPreview(c))).toHaveLength(0)
  })

  it('窓から送って「先に結び付けています」と出た後も、［報告を開く］は1つだけ。選び直しても、探す欄は戻らず［報告を開く］が残る', async () => {
    const w = world()
    w.on = (c) => {
      if (!isLink(c)) return undefined
      mixedOf(w).links = [kit.link(p1)]
      return problem(409, 'lab-report-already-linked')
    }
    show(w)
    await openLink(mixedOf(w))
    await toLinkDialog()
    await press('結び付ける', linkDialog())
    await seen('先に結び付けています')
    expect(within(main()).getAllByRole('button', { name: '報告を開く' })).toHaveLength(1)
    await press('患者を選び直す', main())
    expect(within(main()).getAllByRole('button', { name: '報告を開く' })).toHaveLength(1)
    expect(within(main()).queryByRole('button', { name: '探す' })).toBeNull()
    await kit.expectFocusKept()
  })
})

describe('LI-V12・UI-7-6：画面を移った後のフォーカス（PR #1119 の画面 U3）', () => {
  const focused = (el: () => HTMLElement) => waitFor(() => expect(document.activeElement).toBe(el()))
  const heading = (name: string | RegExp) => () => within(main()).getByRole('heading', { name, level: 1 })
  const [list, reportH] = [heading(/^照合できなかった結果/), heading(/^検査結果の報告/)]

  it('左の列から一覧を開いたときは、押した項目に残す', async () => {
    show(world())
    await waitFor(() => expect(within(nav()).getByRole('button', { name: /^照合できなかった結果/ })).toBeTruthy())
    await press(/^照合できなかった結果/, nav())
    await waitFor(() => expect(rows().length).toBeGreaterThan(0))
    expect(document.activeElement).toBe(within(nav()).getByRole('button', { name: /^照合できなかった結果/ }))
  })

  it.each([
    ['報告（LM3）', '報告を開く', reportHeading],
    ['結び付け（LM2）', '患者を選んで結び付ける', linkHeading],
  ] as const)('%s から［一覧に戻る］：開いていた行に戻し、選んだ状態にはしない。↑↓ でそこから続けられる', async (_n, enter, opened) => {
    const w = world()
    show(w)
    await openList()
    fireEvent.click(kit.rowOf(mixedOf(w).accessionNo))
    await press(enter, main())
    await opened()
    if (enter === '報告を開く') await focused(reportH)
    else await focused(kit.kanaField)
    await press('一覧に戻る', main())
    await focused(() => kit.rowOf(mixedOf(w).accessionNo))
    expect(within(main()).getByRole<HTMLButtonElement>('button', { name: '患者を選んで結び付ける' }).disabled).toBe(true)
    fireEvent.keyDown(document.activeElement!, { key: 'ArrowDown' })
    expect(within(main()).getByRole<HTMLButtonElement>('button', { name: '患者を選んで結び付ける' }).disabled).toBe(false)
    expect(document.activeElement).not.toBe(kit.rowOf(mixedOf(w).accessionNo))
  })

  it('戻る前の行がなくなっていれば、一覧の見出しに置く。読んでいる間に職員が別の欄へ移っていれば、取り上げない', async () => {
    const w = world()
    show(w)
    await openList()
    fireEvent.click(kit.rowOf(mixedOf(w).accessionNo))
    await press('報告を開く', main())
    await reportHeading()
    const row = mixedOf(w)
    row.links = [kit.link(p1)]
    await press('一覧に戻る', main())
    await waitFor(() => expect(rows()).toHaveLength(3))
    await focused(list)

    row.links = []
    await openByAccession(row)
    await reportHeading()
    const wait = deferred()
    w.on = (c) => (kit.isList(c) ? wait.promise : undefined)
    await press('一覧に戻る', main())
    kit.field(/受付番号/).focus()
    w.on = undefined
    await wait.resolve(json({ totalCount: 4, urgentCount: 1, items: w.reports.map(kit.listRow) }))
    await waitFor(() => expect(rows()).toHaveLength(4))
    expect(document.activeElement).toBe(kit.field(/受付番号/))
  })

  it('完了の知らせの［この結び付けを開く］から報告へ：報告の見出しに置く', async () => {
    const w = world()
    show(w)
    await openLink(mixedOf(w))
    await toLinkDialog()
    await press('結び付ける', linkDialog())
    await seen('に結び付けました。確認する医師')
    await press('この結び付けを開く', main())
    await focused(reportH)
  })

  it('検査結果の画面の［結び付けを確かめる］から報告へ：報告の見出しに置く', async () => {
    const r = report('r-x', 'K-X-0001', kit.fileOf(p3), { links: [kit.link(p3)] })
    const item = (kit.detailBody(r, true).items as kit.Json[])[0]!
    const w = world({
      reports: [r],
      on: (c) =>
        c.path === '/api/patients/p-3/lab-results'
          ? json({
              patientId: 'p-3', pendingCount: 1,
              series: [{ sourceId: 'src-a', itemCode: 'ITEM0', itemName: 'HbA1c', unit: '%', otherUnitSeries: [], points: [{ ...item, reportId: r.reportId, collectedOn: r.collectedOn, blockedCorrection: null }] }],
              reports: [{ reportId: r.reportId, collectedOn: r.collectedOn, reportedOn: r.reportedOn, source: { sourceId: 'src-a', code: 'KKC', name: r.sourceName }, link: { linkNo: 1 }, reviewState: 'pending', correctionState: 'none', blockedCorrection: null, hasUrgentFlag: false, hasOutOfReference: true }],
            })
          : undefined,
    })
    show(w, nurse, { patientId: 'p-3', accessReason: null })
    fireEvent.click(await within(nav()).findByRole('button', { name: '検査結果' }))
    await screen.findByRole('article', { name: '検査結果 採取 2026/12/21' })
    await press('結び付けを確かめる', main())
    await focused(reportH)
  })

  it('取り込みの結果の［照合できなかった結果を開く］から一覧へ：一覧の見出しに置く', async () => {
    show(world())
    await kit.openImport()
    fireEvent.change(document.querySelector('input[type=file]')!, { target: { files: [new File(['H'], 'a.csv')] } })
    await press('取り込む', main())
    await waitFor(() => expect(within(main()).getByRole('button', { name: '照合できなかった結果を開く' })).toBeTruthy())
    await press('照合できなかった結果を開く', main())
    await focused(list)
  })

  it('継続管理の作業の［照合できなかった結果を開く］から一覧へ、［作業に戻る］から作業へ：それぞれの見出しに置く', async () => {
    show(world({ on: (c) => kit.careReply(c, p3) }), kit.withCare(nurse))
    await kit.openCareTask()
    await press('照合できなかった結果を開く', main())
    await focused(list)
    await press('作業に戻る', main())
    await screen.findByRole('region', { name: 'この作業の患者' })
    await focused(() => within(main()).getByRole('heading', { level: 1 }))
  })
})

describe('左の列の件数の自動の読み（13.1）', () => {
  it('60秒ごとに件数だけの口で読み、一覧の口（閲覧の記録が残る）は呼ばない。権限のない職種では呼ばない', async () => {
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] })
    try {
      const { calls, view } = show(mixed())
      await settle()
      const before = calls.filter(kit.isCount).length
      await kitAdvance(60_000)
      expect(calls.filter(kit.isCount).length).toBe(before + 1)
      expect(calls.filter(kit.isList)).toHaveLength(0)
      view.unmount()
      const none = show(mixed(), kit.dietitian)
      await settle()
      await kitAdvance(180_000)
      expect(none.calls.filter(kit.isCount)).toHaveLength(0)
    } finally {
      vi.useRealTimers()
    }
  })
})
const mixed = () => world({ reports: [mixedReport()] })
async function kitAdvance(ms: number) {
  vi.advanceTimersByTime(ms)
  await settle()
}
