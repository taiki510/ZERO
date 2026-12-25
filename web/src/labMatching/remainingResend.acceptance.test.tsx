// 取り消しは終わったのに、残る報告を確かめられなかったとき（#1145。リスクA。HZ-528）の受入テスト。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。架空のデータだけを使う。
// 仕様：docs/specs/lab-results-import.md 6.4.1「取り消しは止めない」・13.9 の「完了」、#1145 の【画面の設計】4節・6節の LI-V25。
// 取消の応答（7.6）は残りを返さないので、取り消した職員が残りを知る道は、取消の後の読み直し（7.7）だけである。
//   ここで確かめる：LI-V25 だけ。LI-V23・V24・V27 と、V26 のほかの報告がない場合は、実装のPRで開発担当が書く。
//   設計が決めていないので確かめない：結果が分からない後の送り直しが 200 で、その後の読み直しに失敗したときの文。［もう一度読み込む］を押した後のフォーカスの行き先。
// 用語：A は取り消す報告、X は同じ患者に残る、採取日が同じ別の報告。
import { cleanup, configure, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import {
  alive, button, detailBody, expectFocusKept, fileOf, isDetail, isUnlink, json, link, lost, main, noDialog, openReport, p3, press, problem, report, screenText, seen, show, squeeze, toUnlinkDialog, unlinkDialog, world,
  type Json, type Report,
} from './testkit.test'

configure({ asyncUtilTimeout: 3000 })
vi.setConfig({ testTimeout: 20000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const UNDONE = '架空 冬美（患者ID 0000187）との結び付けを取り消しました。'
const NOT_CHECKED = '取り消しましたが、同じ検体かもしれない別の報告が残っているかを、確かめられませんでした。'
const REMAINS = '同じ検体かもしれない別の報告が、前の患者（患者ID 0000187　架空 冬美）に結び付いたままです（1件）。'
const UNKNOWN = 'いまの状態を確かめられませんでした。送った操作が、記録されていることがあります。'

/** A の 7.7 の応答に、P3 に残る X を足す（項目の名前は設計メモ 6.4.1 の「API に足す項目」の1と2）。 */
function detailWithRemaining(a: Report, x: Report): Json {
  const body = detailBody(a, false)
  const kept = alive(x)!
  const remaining = {
    reportId: x.reportId, linkNo: kept.linkNo, sourceName: x.sourceName, accessionNo: x.accessionNo, collectedOn: x.collectedOn, sameCollectedOn: true, sameOrder: false,
    method: kept.method, linkedAt: kept.linkedAt, linkedBy: kept.linkedBy, byMe: false, reviewState: 'pending',
  }
  return {
    ...body,
    links: (body.links as Json[]).map((l) => ({ ...l, sameSpecimenLinks: [remaining], ...(l.unlink === null ? { previousUnlinks: [], sameSpecimenUnlinked: false } : {}) })),
  }
}

type Answer = () => Response
/** P3 に A と X が結び付いている。取消を送った後は、server.broken が真の間、A の読み直しが失敗する。 */
function setUp(failure: Answer, unlinkAnswer: (next: Answer) => Response) {
  const a = report('r-a', 'K-P3-A1', fileOf(p3), { links: [link(p3)] })
  const x = report('r-x', 'K-P3-X2', fileOf(p3), { links: [link(p3, { method: 'auto' })] })
  const server = { broken: false, failedReads: 0 }
  const w = world({
    reports: [a, x],
    on: (c, next) => {
      if (isUnlink(c)) {
        server.broken = true
        return unlinkAnswer(next)
      }
      if (!isDetail(c, a.reportId)) return undefined
      if (!server.broken) return json(detailWithRemaining(a, x))
      server.failedReads++
      return failure()
    },
  })
  return { a, x, server, w }
}
const alerts = () => screen.queryAllByRole('alert').map((e) => squeeze(e.textContent))

const failures: [string, Answer][] = [
  ['500', () => problem(500, 'x')],
  ['503', () => problem(503, 'x')],
  ['応答がない', lost],
]

describe('REQ-602・HZ-528・LI-V25：取り消した後の読み直しに失敗したとき、残る報告がないように見せない', () => {
  it.each(failures)('取消は 200、読み直しは %s：取り消したことと、残りを確かめられなかったことを両方出す。もう一度失敗しても消えず、読めたら残る報告の注意が出る', async (_name, failure) => {
    const { a, server, w } = setUp(failure, (next) => next())
    const { calls } = show(w)
    await openReport(a)
    await seen('結び付けた方法')
    await toUnlinkDialog('別の患者の検体だった')
    await press('結び付けを取り消す', unlinkDialog())

    const expectNotChecked = async () => {
      await seen(NOT_CHECKED)
      expect(alerts().some((t) => t.includes(squeeze(NOT_CHECKED))), '誤りの知らせ（role=alert）で出す').toBe(true)
      expect(screenText()).toContain(squeeze(UNDONE))
      // 今の読み込みの失敗の文の代わりに出す（ほかの失敗の文と並べない）
      expect(screenText()).not.toContain('検査結果の報告を読み込めませんでした')
      expect(screenText()).not.toContain(squeeze(UNKNOWN))
      expect(button('もう一度読み込む', main()).disabled).toBe(false)
    }
    await expectNotChecked()
    await expectFocusKept()
    noDialog()
    expect(server.failedReads).toBe(1)

    await press('もう一度読み込む', main())
    expect(server.failedReads).toBe(2)
    await expectNotChecked()

    server.broken = false
    await press('もう一度読み込む', main())
    await seen(REMAINS)
    expect(screenText()).toContain('受付番号K-P3-X2')
    expect(button('受付番号 K-P3-X2 の報告を開く', main())).toBeTruthy()
    expect(screenText()).not.toContain(squeeze(NOT_CHECKED))
    // 読み直すだけで、取消は送り直さない
    expect(calls.filter(isUnlink)).toHaveLength(1)
  })

  // 今の画面でも通る（取り消せたか分からないときの文は変えない約束）。実装で「取り消しましたが」を広げすぎると落ちる。
  it.each([
    ['サーバーでは取り消されている', true],
    ['サーバーでも取り消されていない', false],
  ])('取消の応答がなく（%s）、［やめる］の後の読み直しも 5xx：「取り消しましたが」「取り消しました」と出さず、確かめられなかったと出す。もう一度読み直しても同じ', async (_name, recorded) => {
    const { a, server, w } = setUp(() => problem(500, 'x'), (next) => {
      if (recorded) next()
      return lost()
    })
    const { calls } = show(w)
    await openReport(a)
    await seen('結び付けた方法')
    await toUnlinkDialog('別の患者の検体だった')
    await press('結び付けを取り消す', unlinkDialog())
    await seen('取り消せたか、確かめられませんでした。')
    expect(a.links[0]!.unlink !== null, '偽のサーバーの記録').toBe(recorded)
    await press('やめる', unlinkDialog())
    noDialog()

    const expectUnknown = async () => {
      await seen(UNKNOWN)
      expect(alerts().some((t) => t.includes(squeeze(UNKNOWN)))).toBe(true)
      expect(screenText()).not.toMatch(/取り消しました(が|。)/)
      expect(within(main()).queryByRole('button', { name: '結び付けを取り消す' })).toBeNull()
    }
    await expectUnknown()
    await expectFocusKept()
    expect(server.failedReads).toBe(1)
    await press('今の状態を読み直す', main())
    expect(server.failedReads).toBe(2)
    await expectUnknown()
    expect(calls.filter(isUnlink)).toHaveLength(1)
  })
})
