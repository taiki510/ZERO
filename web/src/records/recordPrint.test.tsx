// 記録の版の印刷の窓（#550 の E1）の、実装者の試験。受入テスト（recordPrint*.acceptance.test.tsx）が見ていないところ：版の状態の言葉（紙と同じ）、窓と違う紙、版の読み直し、断りの後の値。架空のデータだけ。
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import { lostOnLockText } from '../questionnaires/text'
import type { PatientRef } from '../shell/PatientBanner'
import { Workspace } from '../shell/Workspace'
import { afterPrint, checks, choosePurpose, entry, held, json, labQuote, nav, openHistory, openPatient, openPrint, openVersion, p1, p2, paperOf, papersOnPage, physician, pressable, printDialog, printed, problem, record, run, runButton, screenText, settle, squeeze, start, version, waitText, type Json, type Rec } from './recordPrintKit.test'

const open = async (records: Rec[], recordId = 'r-1', n = 1, includeVoided = false) => {
  const server = start(records)
  await openHistory(p1, includeVoided)
  return { server, d: await openPrint(recordId, n) }
}
const plain = (d: HTMLElement) => squeeze(d.textContent)
const corrected = (over: Partial<Rec> = {}, n = 2) => record('r-1', { versions: Array.from({ length: n }, (_, i) => version(`${i + 1}つ目`, i === 0 ? {} : { reason: '架空の理由' })), ...over })

describe('REQ-701-1・documents.md 8節：［この版を印刷する］は、サーバーが刷れるかを決める操作 record.version.print で出し分ける', () => {
  // 今の表では、記録を書く操作と刷る操作はどちらも医師だけなので、実際の職種では2つが分かれない。どちらを見ているかは、片方だけを持つセッションで確かめる
  it.each([
    ['刷る操作だけを持つ', 'record.physician.write', true],
    ['記録を書く操作だけを持つ', 'record.version.print', false],
  ])('%s：%s がなければ、出るか＝%s', async (_, missing, shown) => {
    start([corrected()], { ...physician, permissions: physician.permissions.filter((p) => p !== missing) })
    await openHistory(p1)
    await openVersion('r-1', 1)
    await waitText('1つ目の訴え')
    await settle()
    expect(entry() !== null).toBe(shown)
  })
})

describe('documents.md 7.4・20.11：窓の版の状態は、紙の写しの枠と同じ言葉で出す（取消を先に見る）', () => {
  it('取り消した記録の古い版（第1版）：「取消（日付。この版は第2版に置き換え）」と出て、「最新」「訂正済み」だけには見えない', async () => {
    const { d } = await open([corrected({ voided: true })], 'r-1', 1, true)
    expect(plain(d)).toContain('取消（2026/12/20。この版は第2版に置き換え）')
    expect(d.querySelector('[data-state="voided"]')?.textContent).toContain('取消')
    expect(plain(d)).not.toContain('最新')
  })

  it('取り消した記録の最後の版：「取消（日付）」と出て、「最新」と出ない', async () => {
    const { d } = await open([corrected({ voided: true })], 'r-1', 2, true)
    expect(plain(d)).toContain('取消（2026/12/20）')
    expect(plain(d)).not.toMatch(/最新|置き換え/)
  })

  it('3つある版の第1版：すぐ次の版でなく、一番新しい版に置き換えられたと出す', async () => {
    const { d } = await open([corrected({}, 3)])
    expect(plain(d)).toContain('訂正済み（第3版に置き換え）')
  })
})

describe('documents.md 20.13・HZ-006：応答の紙が、窓で確かめた患者・版のものでなければ刷らない', () => {
  it.each([
    ['別の患者の紙', () => paperOf(record('r-1', { patient: p2 }), 1)],
    ['別の版の紙', () => paperOf(corrected(), 2)],
  ])('%s：刷らず、紙を置かず、送り直しもさせない', async (_, paper) => {
    const { server, d } = await open([corrected()])
    server.prints = [() => json({ printId: 'x', printedAt: '2026-12-26T01:31:00Z', paper: paper() }, 201)]
    run(d)
    await waitText('開いている患者か版と違う紙が返ったため、紙を出しませんでした。')
    expect(printed).toHaveLength(0)
    expect(papersOnPage()).toEqual([])
    expect(pressable(runButton(printDialog()!))).toBe(false)
    expect(screen.queryByRole('button', { name: 'もう一度試す' })).toBeNull()
  })

  it.each([
    ['写しの枠の項目がない', (page: Json) => delete page.copyText],
    ['登録の変化の項目がない', (page: Json) => delete page.registrationChangeText],
    ['本文の行がない', (page: Json) => (page.lines = [])],
  ])('紙の形が違う（%s）：欠けたまま刷らず、記録ができたか分からないとして出す', async (_, spoil) => {
    const { server, d } = await open([record('r-1')])
    const paper = paperOf(record('r-1'), 1)
    spoil((paper.pages as Json[])[0]!)
    server.prints = [() => json({ printId: 'x', printedAt: '2026-12-26T01:31:00Z', paper }, 201)]
    run(d)
    await waitText('印刷の記録ができたか分かりません。紙は出ていません。')
    expect(printed).toHaveLength(0)
  })
})

/** 刷る内容の区画（4欄と、そのほかに紙に刷られる中身）。 */
const contentOf = (d: HTMLElement) => squeeze(within(d).getByRole('region', { name: '刷る内容' }).textContent)

describe('documents.md 7.4.3・20.11：4欄のほかに紙に刷られる中身も、刷る前に窓で見える', () => {
  it('栄養指導の記録：指導の時間と形が、「刷る内容」の区画の中、S の前に出る（紙には「指導の時間」「指導の形」が刷られる）', async () => {
    const { d } = await open([record('r-n', { recordType: 'nutrition_guidance' })], 'r-n')
    expect(contentOf(d)).toMatch(/時間30分個別.*r-nの訴え/)
    expect(contentOf(d)).not.toContain('追記した元の記録')
  })

  it('追記：追記した元の記録の版が出る。時間と形は出ない', async () => {
    const { d } = await open([record('r-1'), record('a-1', { recordType: 'physician_addendum', of: 'r-1' })], 'a-1')
    expect(contentOf(d)).toMatch(/追記した元の記録第1版.*a-1の訴え/)
    expect(contentOf(d)).not.toContain('時間')
  })

  it('診察の記録：どちらも出ない', async () => {
    const { d } = await open([record('r-1')])
    expect(contentOf(d)).not.toMatch(/時間|追記した元の記録/)
  })
})

describe('documents.md 20.11：窓が読む版', () => {
  it.each([
    ['別の患者の版', { patientId: 'p-2' }],
    ['別の記録の版', { recordId: 'r-9' }],
    ['別の版', { versionId: 'r-1-v9' }],
  ])('%s が返ったら、中身も目的も出さず、［印刷する］を押せない', async (_, over) => {
    const server = start([record('r-1')])
    await openHistory(p1)
    await openVersion('r-1', 1)
    const good = (await (await server.fetch('/api/records/r-1/versions/r-1-v1')).json()) as Json
    server.versionRead = () => json({ ...good, ...over, subjective: '違う版の訴え' })
    fireEvent.click(entry()!)
    await waitText('この版を読み込めませんでした。開いている患者の記録ではありません。')
    const d = printDialog()!
    expect(plain(d)).not.toContain('違う版の訴え')
    expect(within(d).queryAllByRole('radio')).toHaveLength(0)
    expect(pressable(runButton(d))).toBe(false)
  })

  it('窓を開くときに版を読み直し、開いた後に付いた取消の印（別の患者の値）を、押す前に出す。後ろの版の表示も同じ中身になる', async () => {
    const server = start([record('r-1', { versions: [version('今', { quotations: [labQuote('a', 'HbA1c', '7.4')] })] })])
    await openHistory(p1)
    await openVersion('r-1', 1)
    server.records[0]!.versions[0]!.quotations = [labQuote('a', 'HbA1c', '7.4', { sourceState: 'withdrawn', reportId: null, linkNo: null })]
    const reads = server.versionReads('r-1-v1')
    fireEvent.click(entry()!)
    await waitFor(() => expect(checks(printDialog()!)).toHaveLength(1))
    expect(server.versionReads('r-1-v1')).toBe(reads + 1)
    choosePurpose(printDialog()!)
    expect(pressable(runButton(printDialog()!))).toBe(false)
    expect(plain(printDialog()!)).toContain('印刷できない理由：別の患者の値の確かめにチェックしていません（1件）')
  })

  it.each([
    ['読めない', () => new Response('', { status: 500 })],
    ['知らせる項目（登録の変化）がない', null],
  ])('版が%s：目的も［印刷する］も選べず、［読み直す］で出し直せる', async (_, reply) => {
    const server = start([record('r-1')])
    await openHistory(p1)
    await openVersion('r-1', 1)
    const good = server.session
    if (reply === null) server.session = { ...good, permissions: good.permissions.filter((p) => p !== 'record.version.print') }
    else server.versionRead = reply
    fireEvent.click(entry()!)
    await waitText('この版を読み込めませんでした。')
    const d = printDialog()!
    expect(within(d).queryAllByRole('radio')).toHaveLength(0)
    expect(pressable(runButton(d))).toBe(false)
    server.session = good
    server.versionRead = null
    fireEvent.click(within(d).getByRole('button', { name: '読み直す' }))
    await waitFor(() => expect(within(printDialog()!).getAllByRole('radio')).toHaveLength(3))
    expect(server.printCalls()).toHaveLength(0)
  })

  it('409 copy-unlinked-unacknowledged の後の読み直しでは、選んだ目的は残る（確かめのチェックだけ外れる）', async () => {
    const { server, d } = await open([record('r-1', { versions: [version('今', { quotations: [labQuote('a', 'HbA1c', '7.4')] })] })])
    server.prints = [
      () => {
        server.records[0]!.versions[0]!.quotations = [labQuote('a', 'HbA1c', '7.4', { sourceState: 'withdrawn', reportId: null, linkNo: null })]
        return problem(409, 'copy-unlinked-unacknowledged')
      },
    ]
    run(d, '開示の求め')
    await waitFor(() => expect(checks(printDialog()!)).toHaveLength(1))
    expect((within(printDialog()!).getByRole('radio', { name: '開示の求め' }) as HTMLInputElement).checked).toBe(true)
    expect(checks(printDialog()!)[0]!.checked).toBe(false)
  })
})

describe('documents.md 20.11：断りと、刷った後', () => {
  it('409 lab-result-unreviewed：止めた引用の値と採取日を、［閉じて結果を開く］の横に出す（どの結果かを探させない）。ほかの引用は並べない', async () => {
    const { server, d } = await open([record('r-1', { versions: [version('今', { quotations: [labQuote('a', 'HbA1c', '7.4'), labQuote('b', '随時血糖', '182')] })] })])
    server.prints = [() => problem(409, 'lab-result-unreviewed', { quotationIds: ['q-b'] })]
    run(d)
    const link = await within(d).findByRole('button', { name: '閉じて結果を開く（随時血糖　採取 2026/11/20）' })
    const notice = squeeze(link.closest('[role="alert"]')?.textContent)
    expect(notice).toContain('随時血糖182%採取2026/11/20')
    expect(notice).not.toContain('HbA1c')
  })

  it('印刷の画面を閉じると窓も閉じ、版の横に、記録したことと紙を確かめることを出す（「印刷しました」と言い切らない）。別の版を開くと消える', async () => {
    const { d } = await open([corrected()])
    run(d, '紹介・情報提供')
    await waitFor(() => expect(printed).toHaveLength(1))
    await afterPrint()
    expect(printDialog()).toBeNull()
    await waitText(/第1版の印刷を記録し（目的：紹介・情報提供）、印刷の画面を開きました（\d+:\d+）。紙が出たか、氏名と患者番号を確かめてください。/)
    // 知らせは画面の下に出ることがあるので、フォーカスを移して見える所に送る
    expect(document.activeElement?.textContent).toContain('の印刷を記録し')
    await openVersion('r-1', 2)
    expect(screenText()).not.toContain('の印刷を記録し')
  })

  it('窓を閉じた後に届いた結果の知らせ：同じ患者のうちは「窓を閉じたため」、別の患者を開いたら「前に開いていた患者」と書き、［この知らせを閉じる］で消える', async () => {
    const { server, d } = await open([record('r-1')])
    const wait = held()
    server.prints = [wait.reply]
    run(d)
    await waitFor(() => expect(wait.waiting()).toBe(1))
    fireEvent.click(within(d).getByRole('button', { name: '閉じる' }))
    await wait.release(server.created(server.printCalls()[0]!.path))
    await waitText('印刷の窓を閉じたため、記録の版の印刷の結果を画面に出しませんでした。紙は出ていません。印刷の記録は残っています。')
    await openPatient(p2)
    expect(screenText()).toContain('前に開いていた患者の記録の版の印刷の結果を、画面に出しませんでした。')
    expect(screenText()).not.toContain('印刷の窓を閉じたため')
    fireEvent.click(screen.getByRole('button', { name: 'この知らせを閉じる' }))
    expect(screenText()).not.toContain('印刷の結果')
    expect(document.activeElement).not.toBe(document.body)
  })

  it('UI-4-7：#1539 の前の登録の結果の知らせは、過去の記録で、遅れた印刷の結果の知らせと同じ、面の上に留める1つの包みに並ぶ（別々に留めて重ねない）', async () => {
    const server = start([record('r-1')], { ...physician, permissions: [...physician.permissions, 'patient.register', 'patient.register.view'] })
    const registering = held()
    let answer: Promise<Response> | null = null
    const original = globalThis.fetch
    globalThis.fetch = ((input: RequestInfo | URL, init?: RequestInit) => (String(input) === '/api/patients' && init?.method === 'POST' ? (answer = registering.reply()) : original(input, init))) as typeof fetch
    fireEvent.click(within(await screen.findByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '新しい患者を登録する' }))
    for (const [label, value] of [['氏名（漢字またはアルファベット）*', '試験 花子'], ['氏名（カナ）*', 'シケン ハナコ'], ['生年月日*', '19900202']]) fireEvent.change(screen.getByLabelText(label!), { target: { value } })
    fireEvent.click(screen.getByRole('radio', { name: '女' }))
    fireEvent.click(screen.getByRole('button', { name: '登録する' }))
    await waitFor(() => expect(answer).not.toBeNull())
    fireEvent.click(nav().getByRole('button', { name: /患者を探す/ }))
    fireEvent.click(await screen.findByRole('button', { name: '入力を捨てて移る' }))
    await openHistory(p1)
    const d = await openPrint('r-1', 1)
    const wait = held()
    server.prints = [wait.reply]
    run(d)
    await waitFor(() => expect(wait.waiting()).toBe(1))
    fireEvent.click(within(d).getByRole('button', { name: '閉じる' }))
    await wait.release(server.created(server.printCalls()[0]!.path))
    await registering.release(json({ patientId: 'p-9', patientNumber: '12399', demographicsVersionId: 'v-1', version: 1 }, 201))
    const notice = (text: RegExp) => [...document.querySelectorAll<HTMLElement>('.notice, [data-kind]')].find((n) => text.test(n.textContent))!
    const [print, registered] = [notice(/印刷の窓を閉じたため/), notice(/に送った前の登録は、登録できました/)]
    expect(print.parentElement).toBe(registered.parentElement)
    expect(print.parentElement!.className).toContain('lateNotice')
  })

  it('HZ-006：ロックで消えた問診の入力の知らせ（#546）と、遅れた印刷の結果の知らせは、どちらも出る。片方を閉じても、もう片方は残る', async () => {
    const server = start([record('r-1')])
    cleanup()
    render(<Workspace session={physician} patient={{ patientId: p1.patientId, accessReason: null } as PatientRef} questionnaireLost onUnauthorized={() => undefined} onLock={() => undefined} onLogout={() => Promise.resolve()} />)
    await waitText(lostOnLockText)
    await screen.findByRole('region', { name: '開いている患者' })
    fireEvent.click(nav().getByRole('button', { name: /過去の記録/ }))
    await screen.findByRole('list', { name: /診療の日時の新しい順/ })
    const d = await openPrint('r-1', 1)
    const wait = held()
    server.prints = [wait.reply]
    run(d)
    await waitFor(() => expect(wait.waiting()).toBe(1))
    fireEvent.click(within(d).getByRole('button', { name: '閉じる' }))
    await wait.release(server.created(server.printCalls()[0]!.path))
    await waitText('印刷の窓を閉じたため、記録の版の印刷の結果を画面に出しませんでした。')
    expect(screenText()).toContain(squeeze(lostOnLockText))
    fireEvent.click(screen.getByRole('button', { name: 'この知らせを閉じる' }))
    expect(screenText()).not.toContain('印刷の結果')
    expect(screenText()).toContain(squeeze(lostOnLockText))
  })
})
