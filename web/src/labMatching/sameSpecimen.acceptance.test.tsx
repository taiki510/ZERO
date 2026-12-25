// #1133（取り消した検体の、別の受付番号での送り直し。リスクA、HZ-528）の画面の受入テスト。架空の患者・職員・検査会社だけを使う。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。
// 設計：docs/specs/lab-results-import.md 6.2.1・6.3 の6・7.4・7.5・13.7、画面の文は #1133 の【画面の設計】のコメント（1〜5）。
// X は結び付けようとしている報告、A・B は前に結び付けを取り消した別の報告。
// 確かめないこと：太字（jsdom では見た目が分からない）と、列の重なりは、画面の確認で見る。長い知らせで操作に届くことは web/e2e/lab-matching.e2e.ts。
import { cleanup, configure, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as kit from './testkit.test'
import {
  confirmButton, fileOf, isLink, isPreview, json, link, linkDialog, linkIdOf, linkReasonField, lost, main, me, noDialog, openLink, openList, order3, orderRadio, p1b, p3, pick, press, problem, report, rowOf, screenText, searchAndChoose,
  seen, show, squeeze, unlink, world, writeReason, type Call, type Report, type Unlink, type World,
} from './testkit.test'

configure({ asyncUtilTimeout: 3000 })
vi.setConfig({ testTimeout: 20000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const HEAD = '同じ検体かもしれない別の報告で、この患者との結び付けが前に取り消されています。'
const TAIL = 'この患者の検体か分からないときは、結び付けずに検査会社に問い合わせてください。'
const SAME_REPORT = 'この患者との結び付けは、前に取り消されています。'
const UNDONE = '検体の取り違えと検査会社から連絡'
const STOPPED = '結び付けていません。比べている間に、同じ検体かもしれない別の報告で、この患者との結び付けが取り消されました。'
const REWRITE = '書いてあった理由は消しました。取消の理由を読み、結び付けるときは、理由を書き直してください。'
const WRITE = '取消の理由を読み、結び付けるときは、理由を入れてください。'
const GREW = '並べ直す間に、別の報告の取消が増えたため、書いてあった理由は消しました。上の取消の理由を読み、結び付けるときは、理由を書き直してください。'
const BLOCKED = {
  differs: '違いがあるので、理由を入れてください。',
  sameReport: '前に取り消した患者なので、理由を入れてください。',
  otherReport: '別の報告で結び付けが取り消された患者なので、理由を入れてください。',
}

const orderPanel = () => within(main()).getByRole('region', { name: '検査の指示を選ぶ' })
const panelText = () => squeeze(orderPanel().textContent)
const bodies = (calls: Call[]) => calls.filter(isLink).map((c) => c.body!)
const count = (text: string, part: string) => text.split(squeeze(part)).length - 1
const toDialog = () => press('内容を確かめて結び付ける', main())
const send = () => press('結び付ける', linkDialog())

/** 前に取り消したことにする取消。 */
const undo = (over: Partial<Unlink> = {}) => unlink({ reason: UNDONE, ...over })
/** A：P3 に結び付いた報告（取消は場面で足す）。X と採取日が同じ。 */
const original = (over: Partial<Report> = {}) => report('r-a', 'K-A-0001', { ...fileOf(p3), orderRef: order3.labOrderId }, { links: [link(p3, { order: order3 })], ...over })
/** X：別の受付番号の報告。採取日・指示・識別の欄がすべて A と同じで、違う欄がない。 */
const resent = (over: Partial<Report> = {}) => report('r-x', 'K-X-0002', { ...fileOf(p3), orderRef: order3.labOrderId }, { reason: 'previously-unlinked', ...over })
/** X の生年月日だけを書き誤ったもの（P3 と違うので、取消がなくても理由が要る）。 */
const misprinted = () => resent({ subject: { ...fileOf(p3), birthDate: '1982-01-12', orderRef: order3.labOrderId }, reason: 'demographics-mismatch' })
const undoOriginal = (w: World, over: Partial<Unlink> = {}) => {
  w.reports.find((r) => r.reportId === 'r-a')!.links[0]!.unlink = undo(over)
}

async function openAndChoose(x: Report) {
  await openLink(x)
  await searchAndChoose(p3)
  await waitFor(() => expect(orderPanel()).toBeTruthy())
}

describe('REQ-602・HZ-528（#1133）：LM1 の理由', () => {
  it('previously-unlinked の行に「前に結び付けを取り消した検体かもしれない」と出て、同じ報告を取り消した行・不明な理由と読み分けられる', async () => {
    const a = original()
    a.links[0]!.unlink = undo()
    const x = resent()
    show(world({ reports: [a, x] }))
    await openList()
    expect(rowOf(x.accessionNo).textContent).toContain('前に結び付けを取り消した検体かもしれない')
    expect(rowOf(a.accessionNo).textContent).toContain('結び付けを取り消した（12/22 15:30）')
    expect(rowOf(a.accessionNo).textContent).not.toContain('検体かもしれない')
    expect(screenText()).not.toMatch(/不明な理由|previously-unlinked/)
  })
})

describe('REQ-602・HZ-528（#1133）：LM2・LC1 の、別の報告の取消の知らせ', () => {
  it('違う欄が1つもなくても、受付番号・検査会社・採取日・同じもの・職員・日時・理由を、指示の選びの先頭と窓に同じ文で出す。書いた理由と、窓に出した取消の ID を送って結び付く', async () => {
    const a = original()
    a.links[0]!.unlink = undo()
    const x = resent()
    const { calls } = show(world({ reports: [a, x] }))
    await openLink(x)
    expect(screenText()).not.toContain(squeeze(HEAD)) // 患者を選ぶ前には出さない
    expect(screenText()).not.toContain(squeeze(UNDONE))
    await searchAndChoose(p3)
    const said = squeeze(`${HEAD}受付番号 K-A-0001（架空検査センター、採取 2026/12/21。この結果と採取日・検査の指示が同じ）：架空 美咲が 2026/12/22 15:30 に取り消しました。理由：${UNDONE}${TAIL}`)
    await waitFor(() => expect(panelText()).toContain(said))
    expect(panelText()).toMatch(new RegExp(`^検査の指示を選ぶ(注意)?.{0,2}${squeeze(HEAD)}`)) // 区画の先頭
    expect(panelText()).not.toContain('結び付け直されています')

    await pick(orderRadio(order3))
    expect(linkReasonField()!.value).toBe('') // 取消の理由を写さない
    await writeReason('検査会社に確かめて、この患者の検体と分かった')
    await toDialog()
    const d = squeeze(linkDialog().textContent)
    expect(d).toContain(said)
    expect(d.indexOf(squeeze(HEAD))).toBeLessThan(d.indexOf(squeeze(`受付番号 ${x.accessionNo}`))) // スクロールする区画の先頭
    expect(d).toContain('比べた欄に違いはありません。')
    expect(d).toContain('検査会社に確かめて、この患者の検体と分かった')
    await send()
    expect(bodies(calls)).toHaveLength(1)
    expect(bodies(calls)[0]).toMatchObject({ patientId: 'p-3', labOrderId: order3.labOrderId, reason: '検査会社に確かめて、この患者の検体と分かった', sameSpecimenUnlinkIds: [linkIdOf(a, 1)] })
    await seen('架空 冬美（患者ID 0000187）に結び付けました。')
  })

  it('取消が2件（指示だけ同じで結び直し済み・採取日だけ同じで自分の取消）と、同じ報告の取消があるとき：同じ報告の知らせが先、別の報告は新しい順にすべて、結び直しはその件だけ、最後の1文は1回。選び直すと消える', async () => {
    const a = original({ collectedOn: '2026-12-15', links: [link(p3, { order: order3, unlink: undo({ reason: '理由その一', unlinkedAt: '2026-12-22T07:05:00Z' }) }), link(p3, { linkNo: 2, order: order3 })] })
    const b = report('r-b', 'K-B-0003', fileOf(p3), { links: [link(p3, { unlink: undo({ reason: '理由その二', unlinkedBy: me }) })] })
    const x = resent({ links: [link(p3, { unlink: undo({ reason: '同じ報告の理由' }) })] })
    const { calls } = show(world({ reports: [b, a, x] }))
    await openAndChoose(x)
    const said = squeeze(
      `${HEAD}受付番号 K-A-0001（架空検査センター、採取 2026/12/15。この結果と検査の指示が同じ）：架空 美咲が 2026/12/22 16:05 に取り消しました。理由：理由その一` +
        '受付番号 K-A-0001 の報告は、その後、この患者に結び付け直されています。' +
        `受付番号 K-B-0003（架空検査センター、採取 2026/12/21。この結果と採取日が同じ）：あなたが 2026/12/22 15:30 に取り消しました。理由：理由その二${TAIL}`,
    )
    await waitFor(() => expect(panelText()).toContain(said))
    const check = (text: string) => {
      expect(text).toContain(said)
      expect(text).toContain('理由：同じ報告の理由')
      expect(text.indexOf(squeeze(SAME_REPORT))).toBeGreaterThanOrEqual(0)
      expect(text.indexOf(squeeze(SAME_REPORT))).toBeLessThan(text.indexOf(squeeze(HEAD)))
      expect(count(text, '結び付け直されています')).toBe(1)
      expect(count(text, TAIL)).toBe(1)
      expect(text).not.toMatch(/いまは結び付いていません|別の患者に結び付け直/)
    }
    check(panelText())
    await pick(orderRadio(order3))
    await writeReason('検査会社に確かめた')
    await toDialog()
    check(squeeze(linkDialog().textContent))
    await send()
    expect((bodies(calls)[0]!.sameSpecimenUnlinkIds as string[]).toSorted()).toEqual([linkIdOf(a, 1), linkIdOf(b, 1)])

    cleanup()
    const y = resent()
    show(world({ reports: [b, a, y] }))
    await openAndChoose(y)
    await seen(HEAD)
    await press('患者を選び直す', main())
    expect(screenText()).not.toMatch(new RegExp(`${squeeze(HEAD)}|理由その`))
    await searchAndChoose(p1b) // 別の患者には出さない（この患者のものと読ませない）
    await waitFor(() => expect(orderPanel()).toBeTruthy())
    expect(screenText()).not.toMatch(new RegExp(`${squeeze(HEAD)}|理由その`))
  })

  it('当たる取消がなければ何も出さず、違いがなければ理由も求めずに、今までどおり結び付く', async () => {
    const a = original() // 生きている結び付けは取消ではない
    const x = resent({ reason: 'patient-number-missing' })
    const { calls } = show(world({ reports: [a, x] }))
    await openAndChoose(x)
    await pick(orderRadio(order3))
    expect(screenText()).not.toMatch(/同じ検体かもしれない|結び付け直されています/)
    expect(linkReasonField()).toBeNull()
    await toDialog()
    expect(squeeze(linkDialog().textContent)).not.toContain('同じ検体かもしれない')
    await send()
    expect(bodies(calls)[0]!.reason).toBeNull()
    expect(bodies(calls)[0]!.sameSpecimenUnlinkIds ?? []).toEqual([])
    await seen('架空 冬美（患者ID 0000187）に結び付けました。')
  })
})

describe('REQ-602・HZ-528（#1133）：理由の欄の名前と、押せない理由', () => {
  it.each([
    ['別の報告の取消だけ', () => resent(), /^結び付ける理由（必須。500字まで）/, BLOCKED.otherReport],
    ['同じ報告の取消も', () => resent({ links: [link(p3, { unlink: undo({ reason: '同じ報告の理由' }) })] }), /^結び付ける理由（必須。500字まで）/, BLOCKED.sameReport],
    ['違う欄も', () => misprinted(), /^違いがあっても結び付ける理由（必須。500字まで）/, BLOCKED.differs],
  ] as const)('%s：押せない理由が1つだけ出て、空白だけの理由では窓を開けない。取消の理由は欄に写さない', async (_n, make, name, text) => {
    const a = original()
    a.links[0]!.unlink = undo()
    const x = make()
    show(world({ reports: [a, x] }))
    await openAndChoose(x)
    await pick(orderRadio(order3))
    const reason = within(main()).getByRole<HTMLTextAreaElement>('textbox', { name })
    expect(reason.value).toBe('')
    for (const blank of ['', ' 　\n ']) {
      await writeReason(blank)
      await seen(text)
      for (const no of Object.values(BLOCKED).filter((t) => t !== text)) expect(screenText()).not.toContain(squeeze(no))
      expect(confirmButton().disabled).toBe(true)
    }
    await writeReason('検査会社に確かめた')
    expect(confirmButton().disabled).toBe(false)
  })

  it('指示を選ばずに結び付けるときも、別の報告の取消があれば理由が要る', async () => {
    const a = original()
    a.links[0]!.unlink = undo()
    const x = resent({ subject: fileOf(p3) }) // 指示の識別子がなく、採取日だけが同じ
    show(world({ reports: [a, x] }))
    await openAndChoose(x)
    await pick(kit.noOrderRadio())
    await kit.chooseReviewer(kit.doctor)
    await seen(BLOCKED.otherReport)
    expect(confirmButton().disabled).toBe(true)
  })
})

describe('REQ-602・HZ-528（#1133）：比べている間に別の報告の取消が増えて、409 same-specimen-unlinks-changed で断られた後', () => {
  /** 知らせにフォーカスがある（フォーカスのある要素が、その文を含む）。 */
  const focusOnMessage = () =>
    waitFor(() => {
      expect(document.activeElement).not.toBe(document.body)
      expect(squeeze(document.activeElement?.textContent)).toContain(squeeze(STOPPED))
    })
  /** 比べている間に、別の職員が A の結び付けを取り消す。 */
  async function stopped(x: Report, reason: string | null, on?: World['on']) {
    const w = world({ reports: [original(), x], ...(on === undefined ? {} : { on }) })
    const { calls } = show(w)
    await openAndChoose(x)
    await pick(orderRadio(order3))
    if (reason === null) expect(linkReasonField()).toBeNull()
    else await writeReason(reason)
    await toDialog()
    expect(squeeze(linkDialog().textContent)).not.toContain('同じ検体かもしれない')
    undoOriginal(w)
    await send()
    await seen(STOPPED)
    return { w, calls }
  }

  it('理由を書いていたとき：窓を閉じ、結び付けていないと出し、理由を空にし、取消を知らせ、患者と指示の選びは残す。新しい理由と新しい requestId、知らせた ID で結び付く', async () => {
    const x = misprinted()
    const { calls } = await stopped(x, '生年月日は検査会社の誤記')
    noDialog()
    await seen(`${STOPPED}${REWRITE}`)
    await focusOnMessage()
    await waitFor(() => expect(panelText()).toContain(squeeze(`${HEAD}受付番号 K-A-0001`)))
    expect(panelText()).toContain(squeeze(`理由：${UNDONE}`))
    expect(linkReasonField()!.value).toBe('')
    expect(orderRadio(order3).checked).toBe(true)
    expect(confirmButton().disabled).toBe(true)
    expect(screenText()).not.toContain(squeeze(GREW)) // 上の知らせで伝えている
    expect(screenText()).not.toMatch(/に結び付けました|並べ直しました/)
    expect(x.links).toHaveLength(0)

    await writeReason('取消の理由を読み、検査会社に確かめた')
    await toDialog()
    expect(squeeze(linkDialog().textContent)).toContain(squeeze(UNDONE))
    expect(squeeze(linkDialog().textContent)).not.toContain('検査会社の誤記')
    await send()
    await seen('架空 冬美（患者ID 0000187）に結び付けました。')
    const [first, second] = bodies(calls)
    expect(first).toMatchObject({ reason: '生年月日は検査会社の誤記' })
    expect(first!.sameSpecimenUnlinkIds ?? []).toEqual([])
    expect(second).toMatchObject({ reason: '取消の理由を読み、検査会社に確かめた', sameSpecimenUnlinkIds: ['lk-r-a-1'] })
    expect(second!.requestId).not.toBe(first!.requestId)
    expect(x.links).toHaveLength(1)
  })

  it('理由が要らなかったとき：理由を入れるよう書き、消したとは書かない。入れるまで結び付けられない', async () => {
    const { calls } = await stopped(resent({ reason: 'patient-number-missing' }), null)
    noDialog()
    await seen(`${STOPPED}${WRITE}`)
    await focusOnMessage()
    expect(screenText()).not.toContain('書いてあった理由は消しました')
    await seen(HEAD, panelText)
    await seen(BLOCKED.otherReport)
    expect(confirmButton().disabled).toBe(true)
    expect(bodies(calls)).toHaveLength(1)
  })

  it('並べの読み直しが失敗しても、結び付けていないことと理由を消したことは残り、読めるまで結び付けられない。読めたら取消を知らせ、理由は空のまま', async () => {
    let n = 0
    const x = misprinted()
    await stopped(x, '生年月日は検査会社の誤記', (c) => (isPreview(c) && ++n === 2 ? problem(500, 'x') : undefined))
    noDialog()
    await seen(`${STOPPED}${REWRITE}`)
    await seen('選んだ患者の情報を読み込めませんでした。')
    expect(squeeze(main().textContent).indexOf(squeeze(STOPPED))).toBeLessThan(squeeze(main().textContent).indexOf('選んだ患者の情報を読み込めませんでした。'))
    expect(confirmButton().disabled).toBe(true)
    await press('もう一度読み込む', main())
    await waitFor(() => expect(panelText()).toContain(squeeze(HEAD)))
    expect(linkReasonField()?.value ?? '').toBe('')
    expect(screenText()).not.toContain(squeeze(GREW))
    expect(confirmButton().disabled).toBe(true)
  })

  it('結果が分からない後の送り直し（同じ requestId・同じ本文）で断られたときも、同じ文を出し、結び付けたと言わない', async () => {
    let n = 0
    const x = misprinted()
    const w = world({ reports: [original(), x], on: (c) => (isLink(c) && ++n === 1 ? lost() : undefined) })
    const { calls } = show(w)
    await openAndChoose(x)
    await pick(orderRadio(order3))
    await writeReason('生年月日は検査会社の誤記')
    await toDialog()
    await send()
    await seen('結び付けられたか、確かめられませんでした。')
    undoOriginal(w)
    await send()
    await seen(`${STOPPED}${REWRITE}`)
    noDialog()
    await focusOnMessage()
    expect(linkReasonField()!.value).toBe('')
    expect(screenText()).not.toContain('に結び付けました')
    expect(bodies(calls)[1]).toEqual(bodies(calls)[0])
    expect(x.links).toHaveLength(0)
  })
})

describe('REQ-602・HZ-528（#1133）：ほかの読み直しで、別の報告の取消が増えたとき', () => {
  const DEMOGRAPHICS = '比べている間に、選んだ患者の基本情報が変わりました。結び付けていません。'
  const ORDER = '選んだ検査の指示が、取り消されたか訂正されました。結び付けていません。指示を選び直してください。'
  /** 1回目の結び付けを断り、同時に場面を変える。failOnce：その直後の並べの読み直しを1回失敗させる。 */
  function refusing(x: Report, type: string, change: (w: World) => void, failOnce: boolean) {
    let refused = false
    let failed = false
    const w = world({ reports: [original(), x] })
    w.on = (c) => {
      if (isLink(c) && !refused) {
        refused = true
        change(w)
        return problem(409, type)
      }
      if (failOnce && refused && !failed && isPreview(c)) {
        failed = true
        return problem(500, 'x')
      }
      return undefined
    }
    return w
  }
  const ways = [
    ['patient-demographics-changed', 'patient-demographics-changed', DEMOGRAPHICS, false],
    ['lab-order-not-current', 'lab-order-not-current', ORDER, false],
    ['［もう一度読み込む］（1度失敗した後）', 'patient-demographics-changed', DEMOGRAPHICS, true],
  ] as const
  async function run(w: World, x: Report, lead: string, retry: boolean, reason: string | null) {
    const { calls } = show(w)
    await openAndChoose(x)
    await pick(orderRadio(order3))
    if (reason !== null) await writeReason(reason)
    await toDialog()
    await send()
    await seen(lead)
    if (retry) await press('もう一度読み込む', main())
    await waitFor(() => expect(orderPanel()).toBeTruthy())
    await waitFor(() => expect(within(main()).getByRole('radio', { name: /指示を選ばずに結び付ける/ })).toBeTruthy())
    if (!orderRadio(order3).checked) await pick(orderRadio(order3))
    return calls
  }

  it.each(ways)('%s：取消が増え、理由を書いてあったら、理由を消して、取消の知らせのすぐ下にその訳を出す。上の知らせは変えない。窓を開くと消える', async (_n, type, lead, retry) => {
    const x = misprinted()
    const w = refusing(x, type, (v) => undoOriginal(v), retry)
    const calls = await run(w, x, lead, retry, '生年月日は検査会社の誤記')
    await waitFor(() => expect(panelText()).toContain(squeeze(GREW)))
    expect(panelText()).toMatch(new RegExp(`${squeeze(TAIL)}(注意)?.{0,2}${squeeze(GREW)}`)) // 取消の知らせのすぐ下
    expect(screenText()).toContain(squeeze(lead))
    expect(screenText()).not.toContain(squeeze(STOPPED))
    expect(linkReasonField()!.value).toBe('')
    expect(confirmButton().disabled).toBe(true)
    await writeReason('取消の理由を読み、検査会社に確かめた')
    expect(panelText()).toContain(squeeze(GREW)) // 書き始めても消さない（欄が動く）
    await toDialog()
    expect(squeeze(linkDialog().textContent)).not.toContain(squeeze(GREW))
    await press('やめる', linkDialog())
    expect(screenText()).not.toContain(squeeze(GREW))
    await toDialog()
    await send()
    expect(bodies(calls).at(-1)).toMatchObject({ reason: '取消の理由を読み、検査会社に確かめた', sameSpecimenUnlinkIds: ['lk-r-a-1'] })
  })

  it.each(ways)('%s：取消の並びが同じなら、書いた理由を残し、消したとは出さない', async (_n, type, lead, retry) => {
    const x = misprinted()
    const w = refusing(x, type, () => undefined, retry)
    undoOriginal(w)
    await run(w, x, lead, retry, '取消の理由を読み、検査会社に確かめた')
    await seen(HEAD, panelText)
    expect(linkReasonField()!.value).toBe('取消の理由を読み、検査会社に確かめた')
    expect(screenText()).not.toContain('書いてあった理由は消しました')
  })

  it.each(ways)('%s：取消が増えても、理由が空だったら、消したとは出さず、取消の知らせと理由の欄を出す', async (_n, type, lead, retry) => {
    const x = resent({ reason: 'patient-number-missing' })
    const w = refusing(x, type, (v) => undoOriginal(v), retry)
    await run(w, x, lead, retry, null)
    await seen(HEAD, panelText)
    expect(linkReasonField()!.value).toBe('')
    expect(confirmButton().disabled).toBe(true)
    expect(screenText()).not.toContain('書いてあった理由は消しました')
  })

  it('消した訳の知らせは、［患者を選び直す］で消え、選び直した患者に持ち越さない', async () => {
    const x = misprinted()
    await run(refusing(x, 'patient-demographics-changed', (v) => undoOriginal(v), false), x, DEMOGRAPHICS, false, '生年月日は検査会社の誤記')
    await seen(GREW)
    await press('患者を選び直す', main())
    expect(screenText()).not.toContain(squeeze(GREW))
    await searchAndChoose(p1b)
    await waitFor(() => expect(orderPanel()).toBeTruthy())
    expect(screenText()).not.toContain(squeeze(GREW))
  })
})

describe('REQ-602・HZ-528（#1133）：書式の誤りなど、知らない 400 のとき', () => {
  it('結び付けたとも、確かめられないとも言わない', async () => {
    const a = original()
    a.links[0]!.unlink = undo()
    const x = resent()
    show(world({ reports: [a, x], on: (c) => (isLink(c) ? json({ title: 'x', status: 400 }, 400) : undefined) }))
    await openAndChoose(x)
    await pick(orderRadio(order3))
    await writeReason('検査会社に確かめた')
    await toDialog()
    await send()
    await waitFor(() => expect(screen.queryAllByText(/結び付けていません/).length).toBeGreaterThan(0))
    expect(screenText()).not.toMatch(/に結び付けました|確かめられませんでした/)
  })
})
