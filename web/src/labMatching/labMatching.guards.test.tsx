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
