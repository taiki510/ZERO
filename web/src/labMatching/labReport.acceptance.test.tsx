// 検査結果の報告 LM3 と、窓 LC2 結び付けの取消（#713、リスクA。docs/specs/lab-results-import.md 13.2・13.8・13.9）の受入テスト。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。架空のデータだけを使う。
import { cleanup, configure, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as kit from './testkit.test'
import {
  birthOf, button, clerk, deferred, detailBody, doctor, expectFocusKept, field, isDetail, isUnlink, json, link, linkHeading, lost, main, navText, noDialog, numberOf, nurse, openByAccession, openList, openReport, order1,
  order3, p1, p1b, p3, physician, press, problem, report, reportHeading, screenText, seen, settle, show, squeeze, toUnlinkDialog, unlink, unlinkDialog, unlinkReason, value, world, type Call, type Json, type Report, type World,
} from './testkit.test'

configure({ asyncUtilTimeout: 3000 })
vi.setConfig({ testTimeout: 20000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const reviewed = { reviewId: 'rv-1', reviewedBy: doctor, reviewedAt: '2026-12-22T07:10:00Z' } // 16:10
/** P3 に結び付いた報告。 */
const linkedToP3 = (over: Partial<Report> = {}) => report('r-p3', 'K-P3-1', kit.fileOf(p3), { links: [link(p3, { linkNo: 2, order: order3 })], ...over })
const only = (r: Report, on?: World['on']) => world({ reports: [r, kit.urgentReport()], on })
const unlinks = (calls: Call[]) => calls.filter(isUnlink)
const sendUnlink = () => press('結び付けを取り消す', unlinkDialog())
async function openLinked(r: Report, w = only(r), session = clerk) {
  const { calls } = show(w, session)
  await openReport(r)
  await reportHeading()
  await seen('結び付けた')
  return { w, r, calls }
}

const withheldLinked = '値は、この職種の画面には出ません。医師・看護師・管理栄養士の［検査結果］に出ます。'
const withheldFree = '値は、この職種の画面には出ません。どの患者にも結び付いていないので、医師の［検査結果］にも出ていません。'
const freeNotice = 'この結果は、どの患者にも結び付いていません。'

describe('REQ-602・HZ-524・LI-V14（画面の側）：結び付いていないことと、値の出ない理由', () => {
  it.each([['医事職員', clerk], ['看護師', nurse]] as const)('%s：一度も結び付いていない報告（緊急の印あり）では、どの患者にも結び付いていないことを先に出し、「［検査結果］に出ます」と書かない', async (_n, session) => {
    const r = kit.urgentReport()
    show(world({ reports: [r] }), session)
    await openReport(r)
    await reportHeading()
    await seen(freeNotice)
    await seen('医師の［検査結果］には出ていません。')
    expect(screenText()).not.toContain('の［検査結果］に出ます')
    expect(button('患者を選んで結び付ける', main())).toBeTruthy()
    expect(within(main()).queryByRole('button', { name: '結び付けを取り消す' })).toBeNull()
    if (session === clerk) await seen(withheldFree)
  })

  it('医事職員：結び付いている報告では「［検査結果］に出ます」と書き、項目の名前だけを出す。取り消した直後（開き直さずに）、結び付いていない文に替わる', async () => {
    await openLinked(linkedToP3())
    await seen(withheldLinked)
    expect(screenText()).not.toContain(freeNotice)
    for (const name of ['HbA1c', '空腹時血糖', 'クレアチニン']) expect(screenText()).toContain(name)
    await toUnlinkDialog('別の患者の検体だった')
    await sendUnlink()
    await seen(withheldFree)
    await seen(freeNotice)
    expect(screenText()).not.toContain('の［検査結果］に出ます')
  })

  it('結び付け直した報告（前の結び付けは取消済み、今は生きている）では「［検査結果］に出ます」と書く', async () => {
    await openLinked(report('r-again', 'K-AGAIN-1', kit.fileOf(p1b), { links: [link(p1, { linkNo: 1, unlink: unlink() }), link(p1b, { linkNo: 2 })] }))
    await seen(withheldLinked)
    expect(screenText()).not.toContain(freeNotice)
  })

  it('値を出すかは職種でなく応答の valuesWithheld で決める：医師でも真なら出ない文、偽なら値を出す', async () => {
    const r = linkedToP3()
    await openLinked(r, only(r), physician)
    await seen(value)
    expect(screenText()).not.toContain('値は、この職種の画面には出ません')
    cleanup()
    const w = only(r, (c) => (isDetail(c, r.reportId) ? json(detailBody(r, false)) : undefined))
    await openLinked(r, w, physician)
    await seen(withheldLinked)
    expect(screenText()).not.toContain(value)
  })
})

describe('REQ-602：LM3 に出すもの', () => {
  it('ファイルの側と、ZERO の患者の情報を分けて出す。手で結び付けた職員・日時・違った欄の言葉（6つ）・理由・指示・確認する医師・医師の確認', async () => {
    const r = report('r-all', 'K-ALL-1', { ...kit.fileOf(p1), name: '架空 春', orderRef: 'ref-x' }, { links: [link(p1b, { order: order1, reason: '電話で確かめた', differingFields: ['patientNumber', 'orderRef', 'birthDate', 'sex', 'kana', 'collectedOn'], reviews: [reviewed] })] })
    await openLinked(r)
    const text = screenText()
    for (const part of [birthOf(p1), numberOf(p1b), p1b.name, birthOf(p1b), '65歳', '手で結び付けた（架空 美咲）', '15:24', '電話で確かめた', '架空 一郎', '16:10', '架空検査センター', '2026/12/21', '2026/12/22', 'ref-x'])
      expect(text, part).toContain(squeeze(part))
    expect(text).toContain('採取日（検査の指示の日より前）') // LI-V8 (d)
    expect(text).not.toMatch(/patientNumber|orderRef|birthDate|collectedOn|kana/)
  })

  it('知らない欄の名前は「不明な欄（名前）」と出す', async () => {
    await openLinked(linkedToP3({ links: [link(p3, { reason: 'x', differingFields: ['shinki'] })] }))
    await seen('不明な欄（shinki）')
  })

  it('自動で結び付いた報告は「自動（患者ID・生年月日・性別が一致）」と、氏名・カナを比べていないことを書く（PR #1091 臨床安全 R6）', async () => {
    const r = linkedToP3({ links: [link(p3, { method: 'auto', order: order3 })] })
    show(only(r))
    await openReport(r)
    await seen('自動（患者ID・生年月日・性別が一致）')
    expect(screenText()).toMatch(/氏名・カナは、?比べていません/)
    expect(screenText()).not.toContain('手で結び付けた')
  })

  it('前の結び付けは番号の新しい順に、患者・取り消した職員・日時・理由を出す', async () => {
    const r = report('r-old', 'K-OLD-1', kit.fileOf(p3), {
      links: [link(p1, { linkNo: 1, unlink: unlink({ reason: '理由その一' }) }), link(p1b, { linkNo: 2, unlink: unlink({ reason: '理由その二' }) }), link(p3, { linkNo: 3 })],
    })
    await openLinked(r)
    const text = screenText().slice(screenText().indexOf('前の結び付け'))
    for (const part of [numberOf(p1), numberOf(p1b), '架空美咲', '15:30', '理由その一', '理由その二']) expect(text).toContain(part)
    expect(text.indexOf('理由その二')).toBeLessThan(text.indexOf('理由その一'))
  })

  it('検体の取り違えの疑い（identity-changed）では、確かめ方と結び付け直さないことの全文を出す（HZ-540）', async () => {
    await openLinked(linkedToP3({ blocked: 'identity-changed' }))
    await seen('患者・検体の情報が違う訂正が届いています。検体の取り違えの疑いがあります。検査会社に確かめ、前の患者の結果でないと分かったら、結び付けを理由つきで取り消してください。取り消した報告を、別の患者に結び付け直さないでください')
  })

  it('入ると開いている患者を閉じ、帯2に患者を残さない（LI-V6 のうち、保存していない入力のない場合）', async () => {
    const r = linkedToP3()
    show(only(r), clerk, { patientId: 'p-1', accessReason: null })
    await waitFor(() => expect(kit.banner().textContent).toContain(p1.name))
    await openReport(r)
    await reportHeading()
    await waitFor(() => expect(kit.banner().textContent).toContain('患者を開いていません'))
  })

  it('医師・看護師には、いまの患者を開く［患者を開く］を出し、その患者が開く', async () => {
    const r = linkedToP3()
    await openLinked(r, only(r), nurse)
    await press('患者を開く', main())
    await waitFor(() => expect(kit.banner().textContent).toContain(numberOf(p3)))
  })

  it('403 access-reason-required：理由の窓を出し、選んだ理由を付けて同じ報告を読む。［やめる］なら読まない（コード R2）', async () => {
    const r = linkedToP3()
    const w = only(r, (c) => (isDetail(c, r.reportId) && c.query.get('accessReason') === null ? problem(403, 'access-reason-required', { accessReasonPatients: [{ patientId: 'p-3', linkNos: [2] }] }) : undefined))
    const { calls } = show(w)
    await openReport(r)
    let d = await screen.findByRole('dialog', { name: /理由/ })
    await press('やめる', d)
    noDialog()
    expect(screenText()).not.toContain(numberOf(p3))
    expect(calls.filter((c) => c.path === '/api/lab-reports/r-p3' && c.query.get('accessReason') !== null)).toHaveLength(0)
    await openReport(r)
    d = await screen.findByRole('dialog', { name: /理由/ })
    fireEvent.click(within(d).getByRole('radio', { name: '結果の確認と連絡' }))
    await press('開く', d)
    await seen(numberOf(p3))
    expect(calls.filter((c) => isDetail(c, 'r-p3')).at(-1)!.query.get('accessReason')).toBe('result_followup')
  })

  it('読めないときは誤りを出し、結び付いていないと読ませない', async () => {
    const r = linkedToP3()
    show(only(r, (c) => (isDetail(c, r.reportId) ? problem(500, 'x') : undefined)))
    await openReport(r)
    await waitFor(() => expect(screen.getAllByRole('alert').some((x) => /読み込め/.test(x.textContent))).toBe(true))
    expect(screenText()).not.toContain(freeNotice)
    expect(within(main()).queryByRole('button', { name: /結び付けを取り消す|患者を選んで結び付ける/ })).toBeNull()
  })
})

describe('REQ-602：窓 LC2（重い操作）', () => {
  it('患者・検査・結び付け・起きること・医師の確認を出し、最初のフォーカスは［やめる］。理由が空の間は送れない。送るパスと本文は窓に出したもの', async () => {
    const { calls } = await openLinked(linkedToP3({ links: [link(p3, { linkNo: 2, order: order3, reviews: [reviewed] })] }))
    const d = await toUnlinkDialog()
    const text = squeeze(d.textContent)
    for (const part of [
      numberOf(p3), p3.name, birthOf(p3), '44歳', 'K-P3-1', '架空検査センター', '架空 美咲', '15:24', '2026/12/14',
      'この結果は、上の患者の検査結果から消え、「照合できなかった結果」に戻ります。この結び付けは元に戻せません。結び付け直すと、医師の確認は最初からになります。',
      '医師が確認済みにしています：架空 一郎', '取り消すと、この医師に知らせが出ます。', 'この結果への対応の指示があれば、中止になり、担当の職種に知らせが出ます。', '理由を入れると［結び付けを取り消す］を押せます。',
    ])
      expect(text, part).toContain(squeeze(part))
    expect(document.activeElement).toBe(button('やめる', d))
    expect(button('結び付けを取り消す', d).disabled).toBe(true)
    fireEvent.change(unlinkReason(), { target: { value: ' 　' } })
    expect(button('結び付けを取り消す', unlinkDialog()).disabled).toBe(true)
    fireEvent.change(unlinkReason(), { target: { value: '別の患者の検体だった' } })
    await sendUnlink()
    const [sent] = unlinks(calls)
    expect(sent!.path).toBe('/api/lab-reports/r-p3/links/2/unlink')
    const { requestId, ...rest } = sent!.body!
    expect(String(requestId)).toMatch(/^[0-9a-f-]{36}$/)
    expect(rest).toEqual({ patientId: 'p-3', reason: '別の患者の検体だった' })
  })

  it('医師の確認がなければ「医師はまだ確認していません。」と出し、確認済みと書かない', async () => {
    await openLinked(linkedToP3())
    const text = squeeze((await toUnlinkDialog()).textContent)
    expect(text).toContain('医師はまだ確認していません。')
    expect(text).not.toContain('確認済みにしています')
  })

  it('訂正で確認が最初からになった報告では、訂正の前の値を確認した医師と日時を書く（PR #1091 臨床安全 R3）', async () => {
    await openLinked(linkedToP3({ reviewState: 'pending-corrected', links: [link(p3, { reviews: [reviewed] })] }))
    const text = squeeze((await toUnlinkDialog()).textContent)
    expect(text).toMatch(/訂正の前の値を確認しています：架空一郎.*16:10/)
    expect(text).not.toContain('医師が確認済みにしています')
  })

  it('検体の取り違えの疑い（identity-changed）では、短い注意を窓にも出す（HZ-540）', async () => {
    await openLinked(linkedToP3({ blocked: 'identity-changed' }))
    const text = squeeze((await toUnlinkDialog()).textContent)
    expect(text).toContain(squeeze('患者・検体の情報が違う訂正が届いています。検体の取り違えの疑いがあります。取り消した報告を、別の患者に結び付け直さないでください。'))
  })

  it('完了：LM3 のまま、取り消したことと置き場所を出し、フォーカスを残す。左の列の件数が増える', async () => {
    const { calls } = await openLinked(linkedToP3())
    expect(navText()).toContain('（1件。緊急の印1件）')
    await toUnlinkDialog('別の患者の検体だった')
    await sendUnlink()
    await seen('架空 冬美（患者ID 0000187）との結び付けを取り消しました。この結果は「照合できなかった結果」にあります。')
    noDialog()
    await reportHeading()
    await expectFocusKept()
    await waitFor(() => expect(navText()).toContain('（2件。緊急の印1件）'))
    expect(unlinks(calls)).toHaveLength(1)
  })

  it('［やめる］なら送らず、フォーカスは窓を開いたボタンに戻る。二度押しでも1回だけ送り、送っている間は理由を変えられない', async () => {
    const wait = deferred()
    const r = linkedToP3()
    const { calls } = await openLinked(r, only(r, (c) => (isUnlink(c) ? wait.promise : undefined)))
    await toUnlinkDialog('x')
    await press('やめる', unlinkDialog())
    noDialog()
    await waitFor(() => expect(document.activeElement).toBe(button('結び付けを取り消す', main())))
    expect(unlinks(calls)).toHaveLength(0)
    await toUnlinkDialog('送る理由')
    const b = button('結び付けを取り消す', unlinkDialog())
    fireEvent.click(b)
    fireEvent.click(b)
    await settle()
    expect(unlinks(calls)).toHaveLength(1)
    expect(unlinkReason().readOnly).toBe(true)
    expect(unlinkReason().value).toBe('送る理由')
    await wait.resolve(json({ reportId: 'r-p3', linkNo: 2 }))
  })
})

describe('REQ-602・HZ-006・LI-V5（c）（e の取消の側のうち、画面を移った場合）：同じ患者の2つの報告を取り違えない', () => {
  const X = () => report('r-x', 'K-XXXX-1', kit.fileOf(p1), { itemNames: ['アルブミン'], links: [link(p1)] })
  const Y = () => report('r-y', 'K-YYYY-2', kit.fileOf(p1), { itemNames: ['尿酸'], links: [link(p1)] })

  it.each(['X の応答の前', 'X の応答の後'])('遅れた Y の詳細が %s に届いても、LM3・窓・送ったパスは X のまま', async (when) => {
    const [x, y] = [X(), Y()]
    const [dx, dy] = [deferred(), deferred()]
    const w = world({ reports: [x, y], on: undefined })
    let held = true
    w.on = (c) => (!held ? undefined : isDetail(c, 'r-y') ? dy.promise : isDetail(c, 'r-x') ? dx.promise : undefined)
    const { calls } = show(w)
    await openList()
    await openByAccession(y)
    await reportHeading()
    await seen('検査結果の報告を読み込んでいます…')
    await press('一覧に戻る', main())
    await openByAccession(x)
    await reportHeading()
    held = false
    const answers = [() => dy.resolve(json(detailBody(y, false))), () => dx.resolve(json(detailBody(x, false)))]
    if (when === 'X の応答の後') answers.reverse()
    await answers[0]!()
    if (when === 'X の応答の前') {
      expect(screenText()).not.toMatch(/K-YYYY-2|尿酸/)
      expect(within(main()).queryByRole('button', { name: '結び付けを取り消す' })).toBeNull()
    }
    await answers[1]!()
    await seen('K-XXXX-1')
    expect(screenText()).not.toMatch(/K-YYYY-2|尿酸/)
    const d = await toUnlinkDialog('X の理由')
    expect(squeeze(d.textContent)).toContain('K-XXXX-1')
    expect(squeeze(d.textContent)).not.toContain('K-YYYY-2')
    await sendUnlink()
    expect(unlinks(calls).map((c) => c.path)).toEqual(['/api/lab-reports/r-x/links/1/unlink'])
  })

  it('応答の reportId が頼んだ報告と違えば使わない', async () => {
    const [x, y] = [X(), Y()]
    show(world({ reports: [x, y], on: (c) => (isDetail(c, 'r-x') ? json(detailBody(y, false)) : undefined) }))
    await openReport(x)
    await settle(60)
    expect(screenText()).not.toMatch(/尿酸/)
    expect(within(main()).queryByRole('button', { name: '結び付けを取り消す' })).toBeNull()
  })
})

describe('REQ-602・LI-V10：取消が断られたとき・取り消せたか分からないとき', () => {
  const SENDAGAIN = '取り消せたか、確かめられませんでした。もう一度［結び付けを取り消す］を押してください。同じ操作として送るので、二重には記録されません。理由を直すときは、［やめる］で閉じて、今の状態を確かめてからやり直してください。'
  type Then = (nth: number, next: () => Response, r: Report) => Response | undefined
  function losing(recorded: boolean, then?: Then) {
    const r = linkedToP3()
    let n = 0
    const w = only(r, (c, next) => {
      if (!isUnlink(c)) return undefined
      if (++n > 1) return then?.(n, next, r)
      if (recorded) next()
      return lost()
    })
    return { r, w }
  }
  const refusing = (type: string, before: (r: Report) => void, status = 409, extra: Json = {}) => {
    const r = linkedToP3()
    let first = true
    return { r, w: only(r, (c) => {
      if (!isUnlink(c) || !first) return undefined
      first = false
      before(r)
      return problem(status, type, extra)
    }) }
  }
  const bodies = (calls: Call[]) => unlinks(calls).map((c) => c.body!)

  it.each([['別の職員', kit.other, '架空 美咲が先に取り消しています（15:30）'], ['自分', kit.me, 'あなたが先に取り消しています（15:30）']] as const)('409 already-unlinked（%s）：取り消した職員・時刻・記録された理由を出し、自分の理由で記録したと読ませない', async (_n, by, text) => {
    const { r, w } = refusing('already-unlinked', (x) => (x.links[0]!.unlink = unlink({ unlinkedBy: by, reason: '先に記録された理由' })))
    await openLinked(r, w)
    await toUnlinkDialog('後から書いた理由')
    await sendUnlink()
    await seen(text)
    await seen('いまの操作では記録していません。')
    await seen('先に記録された理由')
    expect(screenText()).not.toContain('後から書いた理由')
    noDialog()
    await expectFocusKept()
  })

  it('400 errors.reason（使えない文字）：窓を閉じず、理由の欄のそばに出し、理由を残す。「確かめられませんでした」と出さない（PR #1091 コード R4）', async () => {
    const r = linkedToP3()
    await openLinked(r, only(r, (c) => (isUnlink(c) ? json({ title: 'x', status: 400, errors: { reason: ['理由を500文字以内で入れてください'] } }, 400) : undefined)))
    await toUnlinkDialog('使えない文字の理由')
    await sendUnlink()
    await waitFor(() => expect(within(unlinkDialog()).getAllByRole('alert').some((x) => x.textContent.includes('理由'))).toBe(true))
    expect(unlinkReason().value).toBe('使えない文字の理由')
    expect(unlinkReason().readOnly).toBe(false)
    expect(screenText()).not.toContain('確かめられませんでした')
  })

  it('409 lab-report-link-conflict：先に変わったことを書き、いまの操作では記録していないと出す', async () => {
    const { r, w } = refusing('lab-report-link-conflict', (x) => {
      x.links[0]!.unlink = unlink()
      x.links.push(link(p1, { linkNo: 3 }))
    })
    await openLinked(r, w)
    await toUnlinkDialog('x')
    await sendUnlink()
    await seen('いまの操作では記録していません。')
    await seen(numberOf(p1))
    noDialog()
    expect(screenText()).not.toContain('との結び付けを取り消しました')
  })

  it('409 request-id-reused：前の操作が記録済みであることと、取り消されていることを出す', async () => {
    const { r, w } = refusing('request-id-reused', (x) => (x.links[0]!.unlink = unlink({ unlinkedBy: kit.me, reason: '前の理由' })))
    await openLinked(r, w)
    await toUnlinkDialog('x')
    await sendUnlink()
    await seen('前に送った操作が、先に記録されています。いまの内容では記録していません。')
    await seen('患者ID 0000187　架空 冬美（1982/01/21）との結び付けは、取り消されています。あなたが15:30に取り消しました。理由：前の理由')
  })

  it('応答がない：窓を開いたまま、理由の欄を読み取り専用にして送り直しを促す。送り直しは同じ requestId・同じ理由で、記録済みなら完了になる', async () => {
    const { r, w } = losing(true)
    const { calls } = await openLinked(r, w)
    await toUnlinkDialog('最初の理由')
    await sendUnlink()
    await seen(SENDAGAIN)
    expect(unlinkReason().readOnly).toBe(true)
    expect(unlinkReason().value).toBe('最初の理由')
    await sendUnlink()
    await seen('との結び付けを取り消しました。')
    const [a, b] = bodies(calls)
    expect(b).toEqual(a)
  })

  it('(a) やめる → まだ結び付いている：時刻を付けて「後から記録されることがあります」と出し、読み直して取り消されていれば、そう出す', async () => {
    const { r, w } = losing(false)
    await openLinked(r, w)
    await toUnlinkDialog('最初の理由')
    await sendUnlink()
    await seen(SENDAGAIN)
    await press('やめる', unlinkDialog())
    await waitFor(() => expect(screenText()).toMatch(/\d\d:\d\dの時点では、まだ患者ID0000187架空冬美（1982\/01\/21）に結び付いています。送った取消が、後から記録されることがあります。/))
    await expectFocusKept()
    r.links[0]!.unlink = unlink({ unlinkedBy: kit.me, reason: '最初の理由' })
    await press('今の状態を読み直す', main())
    await seen('患者ID 0000187　架空 冬美（1982/01/21）との結び付けは、取り消されています。あなたが15:30に取り消しました。理由：最初の理由')
    expect(screenText()).not.toContain('後から記録されることがあります')
  })

  it('(b) やめる → 取り消された後に別の患者に結び付いている：取り消されたことに続けて今の患者を出し、「選んだ患者ではありません」と書かない（PR #1091 臨床安全 R8）', async () => {
    const { r, w } = losing(true)
    await openLinked(r, w)
    await toUnlinkDialog('最初の理由')
    await sendUnlink()
    await seen(SENDAGAIN)
    r.links.push(link(p1, { linkNo: 3 }))
    await press('やめる', unlinkDialog())
    await seen('との結び付けは、取り消されています。')
    await seen('この結果は、患者ID 0000101　架空 春子（1958/03/14）に結び付いています。架空 美咲が15:24に結び付けました。')
    expect(screenText()).not.toContain('ではありません。')
  })

  it('送り直しが成功しても、別の患者に結び付け直されていれば、今の患者を出す（PR #1091 コード R5）', async () => {
    const { r, w } = losing(true, (_n, next, x) => {
      x.links.push(link(p1, { linkNo: 3 }))
      return next()
    })
    await openLinked(r, w)
    await toUnlinkDialog('最初の理由')
    await sendUnlink()
    await seen(SENDAGAIN)
    await sendUnlink()
    await seen('患者ID 0000101　架空 春子（1958/03/14）に結び付いています。')
    expect(screenText()).not.toContain('この結果は「照合できなかった結果」にあります')
  })

  it('(c) やめて理由を変えて開き直すと、新しい requestId で送る。最初の要求が記録済みなら、記録された理由を出す', async () => {
    const { r, w } = losing(false)
    const { calls } = await openLinked(r, w)
    await toUnlinkDialog('最初の理由')
    await sendUnlink()
    await seen(SENDAGAIN)
    await press('やめる', unlinkDialog())
    await seen('後から記録されることがあります')
    await toUnlinkDialog('直した理由')
    r.links[0]!.unlink = unlink({ unlinkedBy: kit.me, reason: '最初の理由' })
    await sendUnlink()
    const [a, b] = bodies(calls)
    expect(b!.requestId).not.toBe(a!.requestId)
    expect(b!.reason).toBe('直した理由')
    await seen('あなたが先に取り消しています')
    await seen('最初の理由')
    expect(screenText()).not.toContain('直した理由')
  })

  it.each([403, 404])('(e) 送り直しが %i なら、最初の操作が記録されたか確かめられなかったことを出す', async (status) => {
    const { r, w } = losing(true, () => problem(status, 'x'))
    await openLinked(r, w)
    await toUnlinkDialog('x')
    await sendUnlink()
    await seen(SENDAGAIN)
    await sendUnlink()
    await seen('最初に送った操作が記録されたか、確かめられませんでした。')
  })
})

describe('REQ-602：取り消した報告を結び付け直す入口', () => {
  it('取り消した後の［患者を選んで結び付ける］で LM2 に入り、取り消した患者を選ばれた状態にしない。番号は次を送る', async () => {
    const r = linkedToP3()
    const { calls } = await openLinked(r)
    await toUnlinkDialog('x')
    await sendUnlink()
    await press('患者を選んで結び付ける', main())
    await linkHeading()
    await waitFor(() => expect(field(/^カナ/).value).toBe('カクウ フユミ'))
    expect(field(/^患者ID/).value).toBe('')
    expect(kit.confirmButton().disabled).toBe(true)
    await kit.searchAndChoose(p3)
    await kit.pick(kit.orderRadio(order3))
    // 前に取り消した患者へ結び付け直すときは、違いがなくても理由を入れる（13.6。PR #1119 の画面 U2・臨床安全 S1）
    expect(kit.linkReasonField(), '理由の欄').not.toBeNull()
    await kit.writeReason('検査会社に確かめ、この患者の検体と分かった')
    await press('内容を確かめて結び付ける', main())
    await press('結び付ける', kit.linkDialog())
    expect(calls.filter(kit.isLink)).toHaveLength(1)
    expect(calls.filter(kit.isLink)[0]!.body).toMatchObject({ patientId: 'p-3', expectedLinkNo: 3, reason: '検査会社に確かめ、この患者の検体と分かった' })
  })

  it('HZ-521・HZ-528：前に取り消した患者をもう一度選ぶと、比べた欄に違いがなくても、理由を入れるまで窓を開けない（空白だけも不可）', async () => {
    const { calls } = await openLinked(linkedToP3())
    await toUnlinkDialog('x')
    await sendUnlink()
    await press('患者を選んで結び付ける', main())
    await linkHeading()
    await kit.searchAndChoose(p3)
    await kit.pick(kit.orderRadio(order3))
    expect(within(main()).queryByRole('textbox', { name: /^結び付ける理由（必須。500字まで）/ }), '必須と書いた理由の欄').not.toBeNull()
    expect(kit.linkReasonField()!.value).toBe('') // 取消の理由を写さない
    expect(kit.linkReasonField()!.placeholder).toBe('')
    await seen('前に取り消した患者なので、理由を入れてください。')
    expect(kit.confirmButton().disabled).toBe(true)
    await kit.writeReason('　 ')
    expect(kit.confirmButton().disabled).toBe(true)
    await kit.writeReason('検査会社に確かめた')
    expect(kit.confirmButton().disabled).toBe(false)
    await press('内容を確かめて結び付ける', main())
    const text = squeeze(kit.linkDialog().textContent)
    expect(text).toContain('比べた欄に違いはありません。')
    expect(text).toContain('検査会社に確かめた')
    expect(calls.filter(kit.isLink)).toHaveLength(0)
  })

  it('前に取り消したのが別の患者だけなら、違いのない患者を選んだときに理由を求めない', async () => {
    const r = report('r-p3', 'K-P3-1', kit.fileOf(p3), { links: [link(p1, { linkNo: 1, unlink: unlink() })] })
    show(only(r))
    await kit.openLink(r)
    await kit.searchAndChoose(p3)
    await kit.pick(kit.orderRadio(order3))
    expect(kit.linkReasonField()).toBeNull()
    expect(kit.confirmButton().disabled).toBe(false)
  })
})

describe('13.8：検査結果の画面 LR から、結び付けを確かめる', () => {
  /** P3 を開いて LR を出す（7.1 の表の形は Workspace.labResults.test.tsx と同じ）。 */
  async function openLabResults(session: kit.Json) {
    const r = linkedToP3()
    const source = { sourceId: 'src-a', code: 'KKC', name: r.sourceName }
    const item = (detailBody(r, true).items as Json[])[0]!
    const w = only(r, (c) =>
      c.path === '/api/patients/p-3/lab-results'
        ? json({
            patientId: 'p-3', pendingCount: 1,
            series: [{ sourceId: 'src-a', itemCode: 'ITEM0', itemName: 'HbA1c', unit: '%', otherUnitSeries: [], points: [{ ...item, reportId: r.reportId, collectedOn: r.collectedOn, blockedCorrection: null }] }],
            reports: [{ reportId: r.reportId, collectedOn: r.collectedOn, reportedOn: r.reportedOn, source, link: { linkNo: 2 }, reviewState: 'pending', correctionState: 'none', blockedCorrection: null, hasUrgentFlag: false, hasOutOfReference: true }],
          })
        : undefined)
    show(w, session as never, { patientId: 'p-3', accessReason: null })
    fireEvent.click(await within(kit.nav()).findByRole('button', { name: '検査結果' }))
    await screen.findByRole('article', { name: '検査結果 採取 2026/12/21' })
    return r
  }

  it('看護師：［結び付けを確かめる］でその報告の LM3 を開き、取消の入口まで行ける', async () => {
    const r = await openLabResults(nurse)
    await press('結び付けを確かめる', main())
    await reportHeading()
    await seen(r.accessionNo)
    expect(button('結び付けを取り消す', main())).toBeTruthy()
  })

  it('取り込みの権限（lab_result.import）のない職員には出さない', async () => {
    await openLabResults(kit.dietitian)
    expect(within(main()).queryByRole('button', { name: '結び付けを確かめる' })).toBeNull()
  })
})
