// #1145（HZ-528）：報告の画面（LM3）と取消の窓（LC2）で、同じ検体かもしれない別の報告を知らせること。実装者が書いた試験。
// 文と置き場は #1145 の【画面の設計】の2〜4節。取り消した後の読み直しの失敗（LI-V25）は remainingResend.acceptance.test.tsx（受入テスト）、
// 検査結果を読む画面は ../labResults/sameSpecimen.test.tsx。架空の患者・架空の検査会社だけを使う。
import { cleanup, configure, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import {
  button, clerk, detailBody, dietitian, expectFocusKept, fileOf, isDetail, isUnlink, link, lost, main, noDialog, openReport, other, p1, p3, press, problem, report, reportHeading, screenText, seen, settle, show, squeeze, toUnlinkDialog,
  unlink, unlinkDialog, world, json, type Json, type Report,
} from './testkit.test'

configure({ asyncUtilTimeout: 3000 })
vi.setConfig({ testTimeout: 20000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const ELSEWHERE = '同じ検体かもしれない別の報告の結び付けが、この患者から取り消されています。'
const BEFORE = 'この報告は、前にこの患者との結び付けが取り消され、結び付け直されています。'
const NOT_CHECKED = '取り消しましたが、同じ検体かもしれない別の報告が残っているかを、確かめられませんでした。'
const REMAINS_NOTICE = '同じ検体かもしれない別の報告が残っています。下の注意を読んでください。'
const RETAKEN = '採り直した正しい検体のこともあります。'

const kept = (n: number, over: Json = {}): Json => ({
  reportId: `r-x${n}`, linkNo: 1, sourceName: '架空検査センター', accessionNo: `K-P3-X${n}`, collectedOn: '2026-12-21', sameCollectedOn: true, sameOrder: true, method: 'auto', linkedAt: '2026-12-22T06:24:00Z', linkedBy: other, byMe: false, reviewState: 'pending', ...over,
})
const undone = (n: number, over: Json = {}): Json => ({
  linkId: `lk-${n}`, sourceName: '架空検査センター', accessionNo: `K-P3-A${n}`, collectedOn: '2026-12-21', sameCollectedOn: true, sameOrder: false, unlinkedAt: `2026-12-22T06:3${n}:00Z`, unlinkedBy: other, byMe: false, reason: '架空の理由',
  nowLinkedToThisPatient: false, sameReport: false, ...over,
})

/** 7.7 の応答の結び付けに、番号ごとに項目を足す。 */
const withLinks = (r: Report, over: Record<number, Json>): Json => {
  const body = detailBody(r, false)
  return { ...body, links: (body.links as Json[]).map((l) => ({ ...l, ...over[l.linkNo as number] })) }
}
async function open(r: Report, over: () => Record<number, Json>, session: Session = clerk, others: Report[] = []) {
  const w = world({ reports: [r, ...others], on: (c) => (isDetail(c, r.reportId) ? json(withLinks(r, over())) : undefined) })
  const { calls } = show(w, session)
  await openReport(r)
  await seen('前の結び付け')
  return calls
}
const panel = () => screen.getByRole('region', { name: 'いまの結び付け' })
const expectInOrder = (t: string, parts: string[]) => {
  const at = parts.map((p) => t.indexOf(squeeze(p)))
  expect(at.every((n) => n >= 0), `${parts.filter((_, i) => at[i]! < 0).join('／')} がない：${t}`).toBe(true)
  expect(at).toEqual([...at].sort((a, b) => a - b))
}

describe('HZ-528・LI-V24：窓 LC2 に、取り消しても残る報告を出す', () => {
  const a = () => report('r-a', 'K-P3-A1', fileOf(p3), { links: [link(p3)] })

  it('1件ずつ全部を、採取日の新しい順に、方法と医師の確認の言葉で出す。報告を開くボタンは置かない', async () => {
    await open(a(), () => ({
      1: {
        sameSpecimenLinks: [
          kept(1, { collectedOn: '2026-12-19', sameCollectedOn: false, method: 'manual' }),
          kept(2, { reviewState: 'reviewed' }),
          kept(3, { collectedOn: '2026-12-20', sameCollectedOn: false, method: 'manual', byMe: true, reviewState: 'pending-corrected' }),
        ],
      },
    }))
    // 生きている結び付けの残る報告は、本体には出さない（窓だけ）
    expect(screenText()).not.toContain('K-P3-X')
    await toUnlinkDialog()
    const d = unlinkDialog()
    const region = within(d).getByRole('region', { name: '取り消す結び付け' })
    expectInOrder(squeeze(region.textContent), [
      'この結び付けを取り消しても、同じ検体かもしれない別の報告は、この患者に結び付いたままです（3件）。',
      '受付番号 K-P3-X2 架空検査センター 採取 2026/12/21（この結果と採取日・検査の指示が同じ）。自動で結び付き。医師が確認済み。',
      '受付番号 K-P3-X3 架空検査センター 採取 2026/12/20（この結果と検査の指示が同じ）。あなたが手で結び付け。訂正の後の値は、医師がまだ確認していない。',
      '受付番号 K-P3-X1 架空検査センター 採取 2026/12/19（この結果と検査の指示が同じ）。架空 美咲が手で結び付け。医師はまだ確認していない。',
      `${RETAKEN}取り消した後に、その報告を開いて確かめてください。`,
      '検査：採取',
    ])
    expect(within(d).queryByRole('button', { name: /開く/ })).toBeNull()
  })

  it('残る報告がなければ、何も足さない', async () => {
    await open(a(), () => ({}))
    await toUnlinkDialog()
    expect(squeeze(unlinkDialog().textContent)).not.toContain('同じ検体')
  })
})

describe('HZ-528・LI-V24：LM3 の、前の患者に残っている報告', () => {
  it('患者ごとに注意を分け、同じ患者と報告の組は1つにする。［…の報告を開く］でその報告だけが開き、前の報告の知らせは残らない', async () => {
    const a = report('r-a', 'K-P3-A1', fileOf(p3), { links: [link(p1, { unlink: unlink() }), link(p3, { linkNo: 2, unlink: unlink() }), link(p3, { linkNo: 3, unlink: unlink() })] })
    const x1 = report('r-x1', 'K-P3-X1', fileOf(p3), { links: [link(p3, { method: 'auto' })] })
    await open(a, () => ({ 1: { sameSpecimenLinks: [kept(5)] }, 2: { sameSpecimenLinks: [kept(1, { sameOrder: false })] }, 3: { sameSpecimenLinks: [kept(1), kept(2, { collectedOn: '2026-12-22' })] } }), clerk, [x1])
    const t = squeeze(panel().textContent)
    expectInOrder(t, [
      'この結果は、どの患者にも結び付いていません。',
      '同じ検体かもしれない別の報告が、前の患者（患者ID 0000187 架空 冬美）に結び付いたままです（2件）。', 'K-P3-X2', '受付番号 K-P3-X1 架空検査センター 採取 2026/12/21（この結果と採取日・検査の指示が同じ）。自動で結び付き。医師はまだ確認していない。',
      `${RETAKEN}この患者の検体でないと確かめられたら、その報告も取り消してください。分からないときは検査会社に問い合わせてください。`,
      '同じ検体かもしれない別の報告が、前の患者（患者ID 0000101 架空 春子）に結び付いたままです（1件）。', 'K-P3-X5',
      '前の結び付け',
    ])
    await press('受付番号 K-P3-X1 の報告を開く', main())
    await seen('自動（患者ID・生年月日・性別が一致）')
    expect(document.activeElement).toBe(await reportHeading())
    expect(screenText()).not.toMatch(/結び付いたままです|K-P3-A1/)
  })

  it('別の患者に結び付け直した報告では、いまの患者の行より前に出す', async () => {
    const a = report('r-a', 'K-P3-A1', fileOf(p1), { links: [link(p3, { unlink: unlink() }), link(p1, { linkNo: 2 })] })
    await open(a, () => ({ 1: { sameSpecimenLinks: [kept(1)] } }))
    expectInOrder(squeeze(panel().textContent), ['前の患者（患者ID 0000187 架空 冬美）に結び付いたままです（1件）。', '架空 春子（カクウ ハルコ）', '結び付けた方法'])
  })

  it('取り消した後：残りがあれば、完了の知らせに「下の注意を読んでください」を続ける。なければ続けない', async () => {
    for (const remains of [true, false]) {
      const a = report('r-a', 'K-P3-A1', fileOf(p3), { links: [link(p3)] })
      await open(a, () => ({ 1: { sameSpecimenLinks: remains ? [kept(1)] : [] } }))
      await toUnlinkDialog('別の患者の検体だった')
      await press('結び付けを取り消す', unlinkDialog())
      await seen('架空 冬美（患者ID 0000187）との結び付けを取り消しました。この結果は「照合できなかった結果」にあります。')
      expect(squeeze(document.activeElement?.textContent).includes(REMAINS_NOTICE)).toBe(remains)
      cleanup()
    }
  })
})

describe('HZ-528・LI-V23・V24：LM3 の、いまの結び付けの前にあった取消', () => {
  const x = () => report('r-x', 'K-P3-X1', fileOf(p3), { links: [link(p3)] })

  it('患者の行の前に出し、次にすることは下の［結び付けを取り消す］。61字の理由は一部も出さず、開いて読む', async () => {
    const long = `${'長'.repeat(57)}ではない`
    await open(x(), () => ({ 1: { sameSpecimenUnlinked: true, previousUnlinks: [undone(1, { reason: long })] } }))
    expectInOrder(squeeze(panel().textContent), [ELSEWHERE, '受付番号 K-P3-A1 架空検査センター 採取 2026/12/21（この結果と採取日が同じ）。架空 美咲が 2026/12/22 15:31 に取り消しました。', '理由の全文を読む（61字）',
      `${RETAKEN}この患者の検体でないと確かめられたら、下の［結び付けを取り消す］で取り消してください。分からないときは検査会社に問い合わせてください。`, '架空 冬美（カクウ フユミ）'])
    const fold = within(panel()).getByText('理由の全文を読む（61字）').closest('details')!
    expect(fold.open).toBe(false)
    expect(within(fold).getByText(long)).toBeTruthy()
  })

  it('取り消せない職員には「取り消せる職員に頼んでください」と書く。60字の理由はそのまま出す', async () => {
    const reason = `${'短'.repeat(56)}ではない`
    const viewer: Session = { ...dietitian, permissions: ['patient.basic.read', 'lab_result.import.view'] }
    await open(x(), () => ({ 1: { sameSpecimenUnlinked: true, previousUnlinks: [undone(1, { reason })] } }), viewer)
    expect(squeeze(panel().textContent)).toContain('取り消せる職員に頼んでください。')
    expect(squeeze(panel().textContent)).toContain(`理由：${reason}`)
    expect(within(panel()).queryByRole('button', { name: '結び付けを取り消す' })).toBeNull()
  })

  it('同じ報告を結び付け直したものだけなら、別の報告とも採り直した検体とも書かない', async () => {
    await open(x(), () => ({ 1: { previousUnlinks: [undone(1, { sameReport: true, sameOrder: true, nowLinkedToThisPatient: true })] } }))
    const box = squeeze(within(panel()).getByText(BEFORE).closest('[role="status"]')?.textContent)
    expect(box).toContain('架空美咲が2026/12/2215:31に取り消しました。')
    expect(box).not.toMatch(/受付番号|別の報告|採り直した/)
  })
})

describe('HZ-528：取り消したと分かった後の読み直しの失敗（設計が決めていない2点。実装で決めた）', () => {
  it('結果が分からない後の送り直しが 200 なら、最初から 200 のときと同じ文を出す。［もう一度読み込む］の後のフォーカスは、失敗ならそのボタン、読めたら完了の知らせ', async () => {
    const a = report('r-a', 'K-P3-A1', fileOf(p3), { links: [link(p3)] })
    const server = { broken: false, posts: 0 }
    const w = world({
      reports: [a],
      on: (c, next) => {
        if (isUnlink(c)) {
          server.posts++
          const reply = next()
          server.broken = true
          return server.posts === 1 ? lost() : reply
        }
        if (!isDetail(c, 'r-a')) return undefined
        return server.broken ? problem(500, 'x') : json(withLinks(a, { 1: { sameSpecimenLinks: [kept(1)] } }))
      },
    })
    const { calls } = show(w)
    await openReport(a)
    await seen('結び付けた方法')
    await toUnlinkDialog('別の患者の検体だった')
    await press('結び付けを取り消す', unlinkDialog())
    await seen('取り消せたか、確かめられませんでした。')
    await press('結び付けを取り消す', unlinkDialog())
    noDialog()
    await seen(NOT_CHECKED)
    expect(screenText()).toContain(squeeze('との結び付けを取り消しました。'))
    expect(screenText()).not.toContain('いまの状態を確かめられませんでした')
    expect(calls.filter(isUnlink)).toHaveLength(2)

    await press('もう一度読み込む', main())
    await settle()
    expect(screenText()).toContain(squeeze(NOT_CHECKED))
    expect(document.activeElement).toBe(button('もう一度読み込む', main()))
    server.broken = false
    await press('もう一度読み込む', main())
    await seen('結び付いたままです（1件）。')
    expect(screenText()).not.toContain(squeeze(NOT_CHECKED))
    await expectFocusKept()
    expect(squeeze(document.activeElement?.textContent)).toContain(squeeze(REMAINS_NOTICE))
  })
})
