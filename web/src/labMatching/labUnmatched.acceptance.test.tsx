// 照合できなかった結果の一覧 LM1 と左の列の件数、継続管理の作業からの入口（#713、リスクA。docs/specs/lab-results-import.md 13.1・13.5、missed-lab-follow-up.md 12.4）の受入テスト。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。架空のデータだけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { resetBoundUser } from '../auth/http'
import type { Session } from '../auth/session'
import { AppWithReload } from '../auth/userSwitchKit.test'
import * as kit from './testkit.test'
import { birthOf, button, careReply, clerk, dietitian, field, isCount, isList, json, kept, linkHeading, main, nav, navText, numberOf, nurse, openCareTask, openList, p1, p1b, p3, press, problem, rowOf, rows, screenText, seen, serve, settle, show, squeeze, unlink, withCare, world, type World } from './testkit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })
afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.unstubAllGlobals()
  localStorage.clear()
  sessionStorage.clear()
})

describe('REQ-602：左の列の件数（どの業務画面からも見える）', () => {
  it('件数と緊急の件数を出す。緊急が0件なら緊急を書かない。0件でも出す', async () => {
    show(world())
    await waitFor(() => expect(navText()).toContain('照合できなかった結果（4件。緊急の印1件）'))
    cleanup()
    show(world({ reports: [kit.cleanReport()] }))
    await waitFor(() => expect(navText()).toContain('照合できなかった結果（1件）'))
    cleanup()
    show(world({ reports: [] }))
    await waitFor(() => expect(navText()).toContain('照合できなかった結果（0件）'))
  })

  it('読めないときは「件数を読み込めません」と出し、0件と読ませない（UI-6-10）', async () => {
    show(world({ on: (c) => (isCount(c) ? problem(500, 'x') : undefined) }))
    await waitFor(() => expect(navText()).toContain('照合できなかった結果（件数を読み込めません）'))
    expect(navText()).not.toMatch(/照合できなかった結果（0件/)
  })

  it('60秒ごとに、件数だけの口で読み直す（一覧の口を自動で読むと、見ていない一覧の閲覧が監査に残る）', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true })
    const w = world()
    const { calls } = show(w)
    await waitFor(() => expect(navText()).toContain('（4件。緊急の印1件）'))
    const before = calls.filter(isCount).length
    w.reports.push(kit.report('r-more', 'K-MORE-1', kit.fileOf(p1), { urgent: true }))
    await act(async () => {
      await vi.advanceTimersByTimeAsync(61_000)
    })
    await waitFor(() => expect(navText()).toContain('（5件。緊急の印2件）'))
    expect(calls.filter(isCount).length).toBeGreaterThan(before)
    expect(calls.filter(isList)).toHaveLength(0)
  })
})

describe('REQ-602・HZ-524（一覧の印と件数）：照合できなかった結果の一覧', () => {
  it('件数・緊急の件数・時点を出し、行に、ファイルに書かれた患者の情報・検査会社・受付番号・日付・理由・印を出す。値は出さない', async () => {
    const w = world()
    w.reports.push(kit.report('r-back', 'K-20261216-0099', kit.fileOf(p3), { blocked: 'identity-changed', links: [kit.link(p3, { unlink: unlink() })] }))
    const { calls } = show(w)
    await openList()
    await seen('5件（うち検査会社の緊急の印あり1件）')
    expect(screenText()).toMatch(/\d\d:\d\d時点の内容/)
    await seen('氏名・生年月日・患者IDは、ファイルに書かれたものです。')
    expect(calls.find(isList)!.query.get('limit')).toBe('500')
    const urgent = squeeze(rowOf('K-20261221-0044').textContent)
    for (const part of ['架空秋子', 'カクウアキコ', '1949/11/30', '女', '303', 'カリウム', '架空検査センター', '12/21', '12/22', '指示の番号に当たる検査の指示がない', '検査会社の緊急の印あり', '15:20']) expect(urgent).toContain(part)
    const mixed = squeeze(rowOf('K-20261221-0052').textContent)
    expect(mixed).toContain('患者IDと指示の患者が違う')
    expect(mixed).toContain('検査会社の印あり')
    expect(mixed).not.toContain('緊急の印')
    const bare = squeeze(rowOf('R-88120').textContent)
    expect(bare).toContain('氏名：書かれていない')
    expect(bare).toContain('（なし）')
    const back = squeeze(rowOf('K-20261216-0099').textContent)
    expect(back).toMatch(/結び付けを取り消した（12\/22.*15:30）/)
    expect(back).toContain('取り込めていない訂正あり')
    expect(squeeze(rowOf('K-20261216-0019').textContent)).not.toMatch(/緊急|検査会社の印あり|訂正あり/)
    expect(screenText()).not.toContain(kit.value)
  })

  it.each([
    ['no-order-ref', '指示の番号がない'], ['order-ref-invalid', '指示の番号の形が正しくない'], ['patient-number-missing', '患者IDがない'], ['patient-number-invalid', '患者IDの形が正しくない'], ['order-not-found', '指示の番号に当たる検査の指示がない'],
    ['patient-not-found', '患者IDに当たる患者がいない'], ['patient-order-mismatch', '患者IDと指示の患者が違う'], ['order-not-finalized', '検査の指示が確定していない'], ['order-cancelled', '検査の指示が取り消されている'],
    ['demographics-mismatch', '生年月日か性別が患者の情報と違う'], ['collected-before-order', '採取日が検査の指示の日より前'], ['new-reason', '不明な理由（new-reason）'],
  ])('照合できなかった理由 %s を「%s」と出す', async (reason, text) => {
    show(world({ reports: [{ ...kit.cleanReport(), reason }] }))
    await openList()
    expect(squeeze(rowOf('K-20261216-0019').textContent)).toContain(text)
    if (reason !== 'new-reason') expect(screenText()).not.toContain(reason)
  })

  it('並びは「緊急の印 → 古い順」（サーバーの順）で始め、「カナの順」は半角をそろえ、カナがない行を最後にする。絞り込みは置かず、並べ替えで行が減らない（HZ-223 の型）', async () => {
    const w = world()
    w.reports.push(kit.report('r-nokana', 'K-NOKANA-1', { ...kit.fileOf(p3), nameKana: '' }))
    show(w)
    await openList()
    const order = () => rows().map((r) => w.reports.find((x) => r.textContent.includes(x.accessionNo))?.reportId)
    const server = ((await serverOrder()) as { reportId: string }[]).map((x) => x.reportId)
    expect(order()).toEqual(server)
    expect(order()[0]).toBe('r-urgent')
    const kana = within(main()).queryByRole('radio', { name: 'カナの順' }) ?? button('カナの順', main())
    fireEvent.click(kana)
    await settle()
    expect(order().slice(0, 2)).toEqual(['r-urgent', 'r-mixed']) // カクウ アキコ → カクウ ハルコ
    expect(order().slice(2, 4).sort()).toEqual(['r-bare', 'r-clean']) // ｶｸｳ ﾌﾕﾐ と カクウ フユミ
    expect(order()[4]).toBe('r-nokana')
    expect(within(main()).queryByRole('textbox', { name: /絞り込/ })).toBeNull()
  })

  it('全体が上限（500件）を超えたら、見つからなくても残っていないとは限らないと出す。超えなければ出さない', async () => {
    const reports = Array.from({ length: 500 }, (_, i) => kit.report(`r-${i}`, `K-MANY-${i}X`, kit.fileOf(p3)))
    show(world({ reports, totalCount: 623 }))
    await openList()
    await seen('623件のうち500件だけを出しています。ここに見つからなくても、残っていないとは限りません。')
    cleanup()
    show(world())
    await openList()
    expect(screenText()).not.toContain('だけを出しています')
  })

  it('0件の文と、読めないときの文を見分ける。読み直しに失敗したら、前の一覧を古い表示と書いて残す', async () => {
    let fail = true
    const w = world({ reports: [], on: (c) => (isList(c) && fail ? problem(500, 'x') : undefined) })
    show(w)
    await openList()
    await seen('照合できなかった結果を読み込めませんでした（結果がないのではありません）。［一覧を読み直す］を押してください。')
    expect(screenText()).not.toContain('照合できなかった結果はありません。')
    fail = false
    await press('一覧を読み直す', main())
    await seen('照合できなかった結果はありません。')
    w.reports = [kit.cleanReport()]
    await press('一覧を読み直す', main())
    await waitFor(() => rowOf('K-20261216-0019'))
    fail = true
    await press('一覧を読み直す', main())
    await seen('照合できなかった結果を読み込めませんでした')
    await seen('古い表示')
    rowOf('K-20261216-0019')
  })

  it('一覧が 403 なら、0件と読める文を出さない', async () => {
    show(world({ on: (c) => (isList(c) ? problem(403, 'forbidden') : undefined) }))
    await openList()
    await waitFor(() => expect(screenText()).toMatch(/権限/))
    expect(screenText()).not.toContain('照合できなかった結果はありません')
  })

  it('選んだ行は報告の ID で持つ：読み直しで行の順が変わっても同じ報告を開き、消えたら選びを外して知らせる（LI-V12 のうち、行が消えたときのフォーカス）', async () => {
    const w = world()
    show(w)
    await openList()
    fireEvent.click(rowOf('K-20261221-0052'))
    w.reports.unshift(kit.report('r-new', 'K-NEW-1', kit.fileOf(p1), { urgent: true, importedAt: '2026-12-01T00:00:00Z' }))
    await press('一覧を読み直す', main())
    await press('報告を開く', main())
    await kit.reportHeading()
    await seen('K-20261221-0052')
    await press('一覧に戻る', main())
    fireEvent.click(rowOf('K-20261221-0052'))
    w.reports.find((r) => r.reportId === 'r-mixed')!.links.push(kit.link(p1b))
    await press('一覧を読み直す', main())
    await seen('選んでいた結果は、一覧からなくなりました（ほかの職員が結び付けたことがあります）。')
    const b = within(main()).queryByRole<HTMLButtonElement>('button', { name: '患者を選んで結び付ける' })
    expect(b === null || b.disabled).toBe(true)
    await kit.expectFocusKept()
  })

  it('緊急の印のある行を選ぶと、すぐ結び付けられないときは医師に知らせるよう帯に出す（PR #1091 臨床安全 R4）', async () => {
    show(world())
    await openList()
    fireEvent.click(rowOf('K-20261221-0044'))
    await waitFor(() => expect(screenText()).toMatch(/医師に知らせて/))
  })
})

describe('REQ-602：受付番号で報告を開く', () => {
  it('自動で結び付いた報告も開ける。番号は本文で送り、URL・履歴・保存領域に残さない', async () => {
    const auto = kit.report('r-auto', 'K-20261214-0031', kit.fileOf(p3), { links: [kit.link(p3, { method: 'auto', order: kit.order3 })] })
    const w = world()
    w.reports.push(auto)
    const { calls } = show(w)
    await openList()
    await kit.openByAccession(auto)
    await kit.reportHeading()
    await seen('架空 冬美')
    expect(calls.find((c) => c.path === '/api/lab-reports/search')!.body).toEqual({ accessionNo: 'K-20261214-0031' })
    expect(calls.some((c) => c.url.includes('K-20261214-0031'))).toBe(false)
    expect(kept()).not.toContain('K-20261214-0031')
  })

  it('同じ受付番号が2つの検査会社にあれば、検査会社と採取日を並べて選ばせ、選んだほうを開く。なければ「この受付番号の報告はありません。」', async () => {
    const a = kit.report('r-a', 'SAME-1', kit.fileOf(p3), { collectedOn: '2026-12-10' })
    const b = kit.report('r-b', 'SAME-1', kit.fileOf(p1), { sourceName: '架空臨床検査', collectedOn: '2026-12-11' })
    const { calls } = show(world({ reports: [a, b] }))
    await openList()
    await kit.openByAccession(b)
    expect(screen.queryByRole('heading', { name: /^検査結果の報告/, level: 1 })).toBeNull() // 勝手にどちらかを開かない
    expect(calls.some((c) => kit.isDetail(c, 'r-a') || kit.isDetail(c, 'r-b'))).toBe(false)
    const pick = screen.getAllByRole('button').filter((x) => /架空臨床検査/.test(squeeze(x.textContent)) || (/開く/.test(x.textContent) && /架空臨床検査/.test(squeeze(x.closest('li,tr')?.textContent))))
    expect(pick.length, '架空臨床検査の報告を選ぶボタン').toBeGreaterThan(0)
    expect(screenText()).toContain('2026/12/11')
    fireEvent.click(pick[0]!)
    await kit.reportHeading()
    await waitFor(() => expect(calls.some((c) => kit.isDetail(c, 'r-b'))).toBe(true))
    expect(calls.some((c) => kit.isDetail(c, 'r-a'))).toBe(false)
    cleanup()
    show(world())
    await openList()
    fireEvent.change(field(/受付番号/), { target: { value: 'K-NONE-1' } })
    await press('開く', main())
    await seen('この受付番号の報告はありません。')
  })

  it('【回帰】#1476 受入条件3：応答を待つ間に受付番号を打ち直したら、前の番号の報告は開かず、フォーカスも打ち直した番号も欄に残る', async () => {
    const auto = kit.report('r-auto', 'K-20261214-0031', kit.fileOf(p3), { links: [kit.link(p3, { method: 'auto', order: kit.order3 })] })
    const wait = kit.deferred()
    const w = world({ on: (c, next) => (c.path === '/api/lab-reports/search' ? wait.promise.then(() => next()) : undefined) })
    w.reports.push(auto)
    const { calls } = show(w)
    await openList()
    const box = field(/受付番号/)
    act(() => box.focus())
    fireEvent.change(box, { target: { value: 'K-20261214-0031' } })
    fireEvent.submit((box as HTMLInputElement).form!)
    await waitFor(() => expect(calls.some((c) => c.path === '/api/lab-reports/search')).toBe(true))
    fireEvent.change(box, { target: { value: 'K-20261214-0032' } })
    await wait.resolve(json({})) // 待たせていた応答（前の番号の報告が1件）が、ここで届く
    await settle(60)
    expect(calls.some((c) => kit.isDetail(c, 'r-auto')), '前の番号の報告を開いた').toBe(false)
    expect(document.activeElement).toBe(field(/受付番号/))
    expect((field(/受付番号/) as HTMLInputElement).value).toBe('K-20261214-0032')
  })

  it('探すのに失敗したときは「ありません」と言わない', async () => {
    show(world({ on: (c) => (c.path === '/api/lab-reports/search' ? problem(500, 'x') : undefined) }))
    await openList()
    await kit.openByAccession(kit.cleanReport())
    await settle(60)
    expect(screenText()).not.toContain('この受付番号の報告はありません')
    await waitFor(() => expect(screenText()).toMatch(/できませんでした|読み込め/))
  })
})

// ---------- 継続管理の作業から（LI-V7。HZ-223 の候補） ----------

const careWorld = (over: Partial<World> = {}) => world({ on: (c) => careReply(c, p3), ...over })
const SEARCHED = '探している患者'
async function openFromCare(session: Session = withCare(clerk), w = careWorld()) {
  const { calls } = show(w, session)
  await openCareTask()
  await press('照合できなかった結果を開く', main())
  await screen.findByRole('heading', { name: /^照合できなかった結果/, level: 1 })
  await seen(SEARCHED)
  await settle()
  return { w, calls }
}

describe('REQ-602・LI-V7：継続管理の作業から開く（探している患者を、結び付ける相手にしない）', () => {
  it.each([['医事職員', clerk], ['看護師', nurse]] as const)('%s：作業の画面の文が替わり、一覧の上に探している患者の氏名・カナ・生年月日・患者IDを出す。一覧は絞らず、行も選ばない', async (_n, s) => {
    const { calls } = show(careWorld(), withCare(s))
    await openCareTask()
    await seen('この患者の結果が「照合できなかった結果」の一覧に残っていないか、氏名・生年月日で探してください。')
    expect(screenText()).not.toContain('一覧を開く画面が、まだありません')
    await press('照合できなかった結果を開く', main())
    await seen(SEARCHED)
    for (const text of [p3.name, p3.nameKana, birthOf(p3), '満44歳', numberOf(p3), '下の一覧は、この患者に絞っていません。', '見つからなければ、検査会社に問い合わせてください。']) await seen(text)
    await waitFor(() => expect(rows()).toHaveLength(4))
    expect(rows().filter((r) => r.getAttribute('aria-selected') === 'true')).toHaveLength(0)
    const b = within(main()).queryByRole<HTMLButtonElement>('button', { name: '患者を選んで結び付ける' })
    expect(b === null || b.disabled).toBe(true)
    expect(squeeze(rows()[0]!.textContent)).toContain('カクウアキコ') // 「カナの順」で始める
    for (const c of calls.filter((x) => x.path.startsWith('/api/lab-re'))) expect(`${c.url}${JSON.stringify(c.body)}`).not.toMatch(/冬美|フユミ|1982-01-21|0000187|p-3/)
  })

  it('管理栄養士にはボタンを出さず、確かめてもらうよう書く', async () => {
    show(careWorld(), withCare(dietitian))
    await openCareTask()
    await seen('「照合できなかった結果」の一覧に、この患者の結果が残っていないか、医師・看護師・医事職員に確かめてもらってください。')
    expect(within(main()).queryByRole('button', { name: '照合できなかった結果を開く' })).toBeNull()
  })

  it('一覧が0件なら、まだ届いていないことがあるので検査会社に問い合わせるよう足す（作業から開いたときだけ）', async () => {
    await openFromCare(undefined, careWorld({ reports: [] }))
    await seen('照合できなかった結果はありません。')
    await seen('この患者の結果は、まだ届いていないことがあります。患者に連絡する前に、検査会社に問い合わせてください。')
  })

  it('LM2 には探している患者を出さず、欄にも入れず、選ばれた状態にもしない。一覧に戻ると残っている。URL・履歴・保存領域に入れない', async () => {
    const { w } = await openFromCare()
    await kit.pressLink(w.reports[1]!) // P1'・P1 の混じった報告
    await linkHeading()
    await waitFor(() => expect(kit.kanaField().value).toBe('カクウ ハルコ'))
    expect(screenText()).not.toMatch(/冬美|フユミ|0000187|1982\/01\/21/)
    expect(kit.numberField().value).toBe('')
    for (const f of [kit.kanaField(), kit.birthField()]) expect(f.value).not.toMatch(/フユミ|1982/)
    expect(kept()).not.toMatch(/冬美|フユミ|1982-01-21|1982\/01\/21|0000187/)
    await press('一覧に戻る', main())
    await seen(SEARCHED)
    await seen(p3.name)
  })

  it('［作業に戻る］は、来た作業を読み直して開く。その後に左の列から一覧を開いても、探している患者は出ない', async () => {
    const { calls } = await openFromCare()
    const reads = () => calls.filter((c) => c.path === '/api/care/tasks/t-lab').length
    const before = reads()
    await press('作業に戻る', main())
    await screen.findByRole('region', { name: 'この作業の患者' })
    expect(reads()).toBeGreaterThan(before)
    await openList()
    expect(screenText()).not.toContain(SEARCHED)
  })

  it.each(['検査結果の取り込み', '患者を探す（F2）', '継続管理（対応候補）'])('左の列の「%s」へ移ったら消える', async (name) => {
    await openFromCare()
    fireEvent.click(within(nav()).getByRole('button', { name }))
    await settle()
    await openList()
    expect(screenText()).not.toContain(SEARCHED)
  })

  it('再読み込み（画面の作り直し）で消え、ふつうの一覧になる', async () => {
    const { w } = await openFromCare()
    cleanup()
    show(w, withCare(clerk))
    await openList()
    expect(screenText()).not.toContain(SEARCHED)
    expect(kept()).not.toMatch(/冬美|フユミ|0000187/)
  })

  // 別の職員がログインしたときは、同じページのまま業務画面に進まず、ページを読み込み直す（session-user-match.md 4.3。#1287 で期待値が変わった）。
  // ① 読み込み直しを1回頼み、その間、業務画面も患者も出ない。② 読み込み直しの代わりに、画面を外し、ページと利用者の結び付きを消して描き直す。
  it.each(['ロックして同じ職員が解く', 'ログアウトして別の職員がログインする'])('%s と消える（PR #1091 セキュリティ R5）', async (scene) => {
    const w = careWorld()
    const session = withCare(clerk)
    const next: Session = scene.startsWith('ロック') ? session : { ...session, userId: 'dev-clerk-02', displayName: '架空 次の人' }
    let current = session
    const reloadPage = vi.fn()
    const on = w.on
    w.on = (c, d) => {
      if (c.path === '/api/auth/session') return json(current)
      if (c.path === '/api/auth/login') {
        current = next
        return json(current)
      }
      if (c.path.startsWith('/api/auth/')) return new Response(null, { status: 204 })
      return on?.(c, d)
    }
    serve(w)
    const { unmount } = render(<AppWithReload reloadPage={reloadPage} />)
    await screen.findByRole('navigation', { name: '業務の行き先' })
    await openCareTask()
    await press('照合できなかった結果を開く', main())
    await seen(SEARCHED)
    if (scene.startsWith('ロック')) {
      await press('ロック', screen.getByRole('banner'))
      expect(screenText()).not.toMatch(/冬美|フユミ|0000187/)
      const lock = await screen.findByRole('dialog', { name: '画面ロック' })
      fireEvent.change(within(lock).getByLabelText('パスワード'), { target: { value: 'dummy' } })
      fireEvent.change(within(lock).getByLabelText('ワンタイムコード'), { target: { value: '123456' } })
      await press('再認証', lock)
    } else {
      await press('ログアウト', screen.getByRole('banner'))
      const form = await screen.findByRole('form', { name: 'ログイン' })
      for (const [label, value] of [['医療機関コード', 'kakuu'], ['利用者ID', 'dev-clerk-02'], ['パスワード', 'dummy'], ['ワンタイムコード', '123456']] as const) fireEvent.change(within(form).getByLabelText(label), { target: { value } })
      await press('ログイン', form)
      await waitFor(() => expect(reloadPage).toHaveBeenCalledTimes(1))
      expect(screen.queryByRole('navigation', { name: '業務の行き先' })).toBeNull()
      expect(screenText()).not.toMatch(/冬美|フユミ|0000187|探している患者/)
      unmount()
      resetBoundUser()
      render(<AppWithReload reloadPage={reloadPage} />)
    }
    await screen.findByRole('navigation', { name: '業務の行き先' })
    expect(screen.getByRole('banner').textContent).toContain(next.displayName)
    expect(reloadPage).toHaveBeenCalledTimes(scene.startsWith('ロック') ? 0 : 1)
    await openList()
    expect(screenText()).not.toMatch(/探している患者/)
    expect(kept()).not.toMatch(/冬美|フユミ|0000187/)
  })
})

/** 偽のサーバーが返す一覧の並び（カナの順の前の、サーバーの順）。 */
async function serverOrder(): Promise<unknown[]> {
  const r = await fetch('/api/lab-reports/unmatched?limit=500')
  return ((await r.json()) as { items: unknown[] }).items
}
