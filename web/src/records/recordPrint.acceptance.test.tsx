// 実装前の受入テスト（#550 の E1、リスクA）：記録の版の印刷の窓。
// 正本：docs/specs/documents.md 7.4（どの版を刷れるか）・20.8（引用と予診の状態）・20.10（目的）・20.11（窓）・20.17（登録の変化）・20.18・23節（結び付けの取消の知らせ）、#550 の画面の設計。
// 遅れて届いた応答と、印刷用の中身を捨てる契機は recordPrintLate.acceptance.test.tsx、紙の大きさとページは web/e2e/record-version-print.e2e.ts。
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import {
  LITERAL, PRINT_ENTRY, PURPOSES, admin, afterPrint, checks, choosePurpose, clerk, closeDialog, dietitianSession, entry, held, json, labQuote, nav, num7, nurse, openHistory, openPrint, openVersion, p1, paperOf, papersOnPage, physician,
  preinterviewQuote, pressable, printDialog, printed, problem, purposes, record, run, runButton, screenText, settle, squeeze, start, version, versionId, versionsButton, waitText, type Json, type Rec,
} from './recordPrintKit.test'

const PATH = (recordId: string, n: number) => `/api/records/${recordId}/versions/${versionId(recordId, n)}/prints`
const plain = (d: HTMLElement) => squeeze(d.textContent)
/** 理由がなければ、項目は null でも、なくてもよい。 */
const bodyOf = (body: Json): Json => ({ accessReason: null, ...body })
const UNKNOWN = '印刷の記録ができたか分かりません。紙は出ていません。'
const ACK = '別の患者の値が載ることを確かめ、写しが要ると判断した'
const UNREVIEWED =
  '紙は出ていません。次の検査結果を、医師がまだ確認していません。この結果か、同じ検体かもしれない別の結果で、この患者との結び付けが取り消されたことがあるため、確認するまで印刷できません。'
const unlinked = (id: string, item: string, value: string) => labQuote(id, item, value, { sourceState: 'withdrawn', reportId: null, linkNo: null })
const printOf = (records: Rec[], recordId = 'r-1', n = 1) => async () => {
  const server = start(records)
  await openHistory(p1)
  return { server, d: await openPrint(recordId, n) }
}
const alerts = () => screen.queryAllByRole('alert').map((a) => squeeze(a.textContent)).join('')

describe('#550 E1 DOC-V21 誰が、どの版を刷れるか（7.4）', () => {
  it('医師：過去の記録で版を開くと［この版を印刷する］が出る。版を開くまでは出ない', async () => {
    start([record('r-1')])
    await openHistory(p1)
    expect(entry()).toBeNull()
    await openVersion('r-1', 1)
    await waitFor(() => expect(pressable(entry())).toBe(true))
  })

  it.each([['看護師', nurse], ['管理栄養士', dietitianSession]] as const)('%s：版は開けるが、［この版を印刷する］は出ない', async (_, session) => {
    const server = start([record('r-1', { versions: [version('前'), version('今', { reason: '架空の理由' })] })], session)
    await openHistory(p1)
    await openVersion('r-1', 1)
    await settle()
    expect(screenText()).toContain('前の訴え')
    expect(entry()).toBeNull()
    expect(screen.queryByRole('button', { name: new RegExp(PRINT_ENTRY) })).toBeNull()
    expect(server.printCalls()).toHaveLength(0)
  })

  it.each([['医事職員', clerk], ['管理者', admin]] as const)('%s：過去の記録への行き先がなく、印刷の入口もない', async (_, session) => {
    start([record('r-1')], session)
    await screen.findByRole('navigation', { name: '業務の行き先' })
    await settle()
    expect(nav().queryByRole('button', { name: /過去の記録/ })).toBeNull()
    expect(entry()).toBeNull()
  })

  const kinds: [string, Rec[], string, number, boolean][] = [
    ['訂正も引用もない第1版', [record('r-1')], 'r-1', 1, false],
    ['訂正された前の版（第1版）', [record('r-1', { versions: [version('前'), version('今', { reason: '架空の理由' })] })], 'r-1', 1, false],
    ['訂正した最新の版（第2版）', [record('r-1', { versions: [version('前'), version('今', { reason: '架空の理由' })] })], 'r-1', 2, false],
    ['取消した記録の版', [record('r-1', { voided: true })], 'r-1', 1, true],
    ['追記', [record('r-1'), record('a-1', { recordType: 'physician_addendum', of: 'r-1' })], 'a-1', 1, false],
    ['栄養指導の記録', [record('n-1', { recordType: 'nutrition_guidance' })], 'n-1', 1, false],
  ]
  it.each(kinds)('医師は、%sを刷れる。送り先はその記録のその版で、患者・受付・目的を添える', async (_, records, recordId, n, includeVoided) => {
    const server = start(records)
    await openHistory(p1, includeVoided)
    const d = await openPrint(recordId, n)
    run(d, '紹介・情報提供')
    await waitFor(() => expect(printed).toHaveLength(1))
    expect(printed[0]!.papers).toEqual([versionId(recordId, n)])
    expect(server.printCalls()).toHaveLength(1)
    const call = server.printCalls()[0]!
    expect(call.path).toBe(PATH(recordId, n))
    expect(bodyOf(call.body)).toEqual({ patientId: 'p-1', encounterId: 'enc-1', purpose: 'referral', acknowledgedUnlinkedQuotationIds: [], accessReason: null })
  })

  it('下書きの行には、版を開く道も［この版を印刷する］も出ない', async () => {
    start([record('r-1', { draft: true })])
    await openHistory(p1)
    await settle()
    expect(versionsButton('r-1')).toBeNull()
    expect(entry()).toBeNull()
  })
})

describe('#550 E1 DOC-V21 窓：何を刷るかを、押す前に確かめられる（20.11）', () => {
  it('患者（氏名と患者番号）・記録の日付・版・状態・内容の全体が出る。フォーカスは［やめる］、目的は選んだ状態にしない。選ぶまで［印刷する］を押せない', async () => {
    const quotes = [labQuote('a', 'HbA1c', '7.4'), preinterviewQuote('w')]
    const { server, d } = await printOf([record('r-1', { versions: [version('前', { quotations: quotes }), version('今', { reason: '架空の理由' })] })])()
    for (const t of [p1.name, num7(p1), '2026/12/10', '第1版', '訂正済み', '前の訴え', '前の所見', '前の評価', '前の計画', 'HbA1c', '7.4', '体重', '58.9']) expect(plain(d)).toContain(squeeze(t))
    expect(plain(d)).not.toContain('今の訴え')
    expect(document.activeElement).toBe(within(d).getByRole('button', { name: 'やめる' }))
    expect(purposes(d)).toEqual(PURPOSES.map((label) => ({ label, chosen: false })))
    expect(pressable(runButton(d))).toBe(false)
    fireEvent.click(runButton(d)!)
    await settle()
    expect(server.printCalls()).toHaveLength(0)
    choosePurpose(d)
    expect(pressable(runButton(d))).toBe(true)
  })

  it.each([['最新', false, 2, /最新/], ['取消', true, 2, /取消/]] as const)('版の状態が「%s」と出る', async (_, voided, n, state) => {
    start([record('r-1', { voided, versions: [version('前'), version('今', { reason: '架空の理由' })] })])
    await openHistory(p1, voided)
    const d = await openPrint('r-1', n)
    expect(plain(d)).toMatch(state)
    if (voided) expect(plain(d)).not.toContain('最新')
  })

  it.each([['開示の求め', 'disclosure_request'], ['紹介・情報提供', 'referral'], ['その他', 'other']] as const)('目的「%s」は、符号 %s で送る', async (label, code) => {
    const { server, d } = await printOf([record('r-1')])()
    run(d, label)
    await waitFor(() => expect(server.printCalls()).toHaveLength(1))
    expect(server.printCalls()[0]!.body.purpose).toBe(code)
  })

  it('第2版：訂正の理由の文は窓に出さず、理由があることと、紙に入らないことだけを出す。第1版には出さない', async () => {
    const { d } = await printOf([record('r-1', { versions: [version('前'), version('今', { reason: '架空の理由の文' })] })], 'r-1', 2)()
    expect(plain(d)).toContain('訂正の理由あり（この紙には入っていません）')
    expect(plain(d)).not.toContain('架空の理由の文')
    await closeDialog()
    expect(plain(await openPrint('r-1', 1))).not.toContain('訂正の理由あり')
  })

  it('確定した、取り消していない追記の数だけを「この紙には入りません」と出す（取消した追記・下書きの追記は数えない）', async () => {
    const add = (id: string, over: Partial<Rec> = {}) => record(id, { recordType: 'physician_addendum', of: 'r-1', ...over })
    const { d } = await printOf([record('r-1'), add('a-1'), add('a-2'), add('a-3', { voided: true }), add('a-4', { draft: true })])()
    expect(plain(d)).toContain('追記が2件あります。この紙には入りません。')
  })

  it('追記が0件なら、追記の文を出さない', async () => {
    const { d } = await printOf([record('r-1')])()
    expect(plain(d)).not.toMatch(/追記が\d+件/)
  })

  it.each([[['name'], /氏名の登録が変わ/, /生年月日の登録が変わ/], [['birth_date'], /生年月日の登録が変わ/, /氏名の登録が変わ/]] as const)('確定の後に患者の登録（%s）が変わっていたら、刷る前に窓で知らせる（文の細部は設計にない）', async (changed, shown, hidden) => {
    const { d } = await printOf([record('r-1', { versions: [version('今', { demographicsChanged: [...changed] })] })])()
    expect(plain(d)).toMatch(shown)
    expect(plain(d)).not.toMatch(hidden)
  })

  it('登録が変わっていなければ、変わったと出さない', async () => {
    const { d } = await printOf([record('r-1')])()
    expect(plain(d)).not.toMatch(/登録が変わ/)
  })

  it.each(['やめる', 'Escape'])('%s で閉じると、何も送らず、紙も置かず、フォーカスが見失われない', async (how) => {
    const { server, d } = await printOf([record('r-1')])()
    choosePurpose(d)
    if (how === 'Escape') fireEvent.keyDown(document.activeElement ?? d, { key: 'Escape' })
    else fireEvent.click(within(d).getByRole('button', { name: how }))
    await waitFor(() => expect(printDialog()).toBeNull())
    await settle()
    expect(server.printCalls()).toHaveLength(0)
    expect(papersOnPage()).toEqual([])
    expect(document.activeElement).not.toBe(document.body)
  })
})

describe('#550 E1 DOC-V21 結び付けの取消がある引用（別の患者の値かもしれない）', () => {
  /** そのチェックだけを囲む範囲の文字。どの値のチェックかが読めること。 */
  const around = (box: HTMLElement): string => {
    let at: HTMLElement = box
    while (at.parentElement !== null && at.parentElement.querySelectorAll('input[type="checkbox"]').length === 1) at = at.parentElement
    return squeeze(at.textContent)
  }

  it('結び付けが取り消された検査結果の引用が2つ：値ごとのチェックが両方そろうまで押せない。外すとまた押せない。確かめた引用の ID だけを送る（予診の取消は、チェックも ID もなし）', async () => {
    const quotes = [unlinked('a', 'HbA1c', '7.4'), unlinked('b', '随時血糖', '182'), preinterviewQuote('w', { sourceState: 'withdrawn' }), labQuote('c', 'LDL', '121')]
    const { server, d } = await printOf([record('r-1', { versions: [version('今', { quotations: quotes })] })])()
    const boxes = checks(d)
    expect(boxes).toHaveLength(2)
    expect(boxes.map((b) => b.checked)).toEqual([false, false])
    for (const b of boxes) expect(squeeze(b.labels?.[0]?.textContent)).toContain(squeeze(ACK))
    expect(around(boxes[0]!)).toContain('7.4')
    expect(around(boxes[1]!)).toContain('182')
    choosePurpose(d)
    expect(pressable(runButton(d))).toBe(false)
    fireEvent.click(boxes[0]!)
    expect(pressable(runButton(d))).toBe(false)
    fireEvent.click(boxes[1]!)
    expect(pressable(runButton(d))).toBe(true)
    fireEvent.click(boxes[0]!)
    expect(pressable(runButton(d))).toBe(false)
    fireEvent.click(boxes[0]!)
    fireEvent.click(runButton(d)!)
    await waitFor(() => expect(printed).toHaveLength(1))
    expect([...(server.printCalls()[0]!.body.acknowledgedUnlinkedQuotationIds as string[])].sort()).toEqual(['q-a', 'q-b'])
  })

  it('予診の取消の引用だけなら、チェックを求めず、確かめた ID も送らない', async () => {
    const { server, d } = await printOf([record('r-1', { versions: [version('今', { quotations: [preinterviewQuote('w', { sourceState: 'withdrawn' })] })] })])()
    expect(checks(d)).toHaveLength(0)
    run(d)
    await waitFor(() => expect(server.printCalls()).toHaveLength(1))
    expect(server.printCalls()[0]!.body.acknowledgedUnlinkedQuotationIds).toEqual([])
  })

  it('窓を閉じて開き直すと、前のチェックと目的は残っていない', async () => {
    const { d } = await printOf([record('r-1', { versions: [version('今', { quotations: [unlinked('a', 'HbA1c', '7.4')] })] })])()
    fireEvent.click(checks(d)[0]!)
    choosePurpose(d)
    await closeDialog()
    const again = await openPrint('r-1', 1)
    expect(checks(again).map((b) => b.checked)).toEqual([false])
    expect(purposes(again).filter((p) => p.chosen)).toEqual([])
  })

  it('同じ検体かもしれない別の報告で取消があった引用：頭の1行と、引用の下の文と、結果を開く道が出る。チェックは求めず、押せる。「別の患者の値」とは書かない', async () => {
    const { server, d } = await printOf([record('r-1', { versions: [version('今', { quotations: [labQuote('a', 'HbA1c', '7.4', { sameSpecimenUnlinkExists: true }), labQuote('b', '随時血糖', '182')] })] })])()
    expect(plain(d)).toContain(squeeze('印刷の前に読む知らせが1件あります（HbA1c　採取 2026/11/20）。'))
    const line = '同じ検体かもしれない別の報告で、この患者との結び付けが取り消されたことがあります。取消の理由は、結果を開くと読めます。'
    expect(plain(d).split(squeeze(line))).toHaveLength(2)
    expect(plain(d)).not.toContain('別の患者の値')
    expect(checks(d)).toHaveLength(0)
    choosePurpose(d)
    expect(pressable(runButton(d))).toBe(true)
    fireEvent.click(within(d).getByRole('button', { name: /閉じて結果を開く/ }))
    await waitFor(() => expect(server.calls.some((c) => c.path === '/api/lab-reports/rep-a')).toBe(true))
    expect(printDialog()).toBeNull()
    expect(server.calls.some((c) => c.path === '/api/lab-reports/rep-b')).toBe(false)
    expect(server.calls.some((c) => c.path === '/api/patients/p-1/lab-results')).toBe(true)
    expect(server.printCalls()).toHaveLength(0)
  })

  it('取消がなければ（偽）、知らせも［閉じて結果を開く］も出さない', async () => {
    const { d } = await printOf([record('r-1', { versions: [version('今', { quotations: [labQuote('a', 'HbA1c', '7.4')] })] })])()
    expect(plain(d)).not.toContain('印刷の前に読む知らせ')
    expect(plain(d)).not.toContain('取り消されたことがあります')
    expect(within(d).queryByRole('button', { name: /閉じて結果を開く/ })).toBeNull()
  })
})

describe('#550 E1 サーバーが断ったとき：紙を出さず、次にできることを出す', () => {
  const twoQuotes = () => [record('r-1', { versions: [version('今', { quotations: [labQuote('a', 'HbA1c', '7.4'), labQuote('b', '随時血糖', '182'), labQuote('c', 'LDL', '121')] })] })]

  it('DOC-V25（記録の版の窓だけ）：409 lab-result-unreviewed は、決めた文と、引用ごとの［閉じて結果を開く］、確認した後に消えることを出す。押すと同じ患者のその報告へ行く', async () => {
    const { server, d } = await printOf(twoQuotes())()
    server.prints = [() => problem(409, 'lab-result-unreviewed', { quotationIds: ['q-a', 'q-b'] })]
    run(d)
    await waitText(UNREVIEWED)
    expect(screenText()).toContain('確認すると、この結果は、確認する医師の「未確認の結果」から消えます。')
    expect(screenText()).not.toContain('結び付け直した')
    const opens = within(printDialog()!).getAllByRole('button', { name: /閉じて結果を開く/ })
    expect(opens).toHaveLength(2)
    expect(printed).toHaveLength(0)
    expect(papersOnPage()).toEqual([])
    fireEvent.click(opens[1]!)
    await waitFor(() => expect(server.calls.some((c) => c.path === '/api/lab-reports/rep-b')).toBe(true))
    expect(server.calls.some((c) => c.path === '/api/lab-reports/rep-a')).toBe(false)
    expect(printDialog()).toBeNull()
    expect(server.printCalls()).toHaveLength(1)
  })

  it('409 lab-result-unreviewed の引用が画面の版にない ID なら、版を読み直すよう案内する', async () => {
    const { server, d } = await printOf(twoQuotes())()
    server.prints = [() => problem(409, 'lab-result-unreviewed', { quotationIds: ['q-unknown'] })]
    run(d)
    await waitText('版を読み直してください。')
    const before = server.versionReads('r-1-v1')
    fireEvent.click(within(printDialog()!).getByRole('button', { name: '読み直す' }))
    await waitFor(() => expect(server.versionReads('r-1-v1')).toBeGreaterThan(before))
    expect(server.printCalls()).toHaveLength(1)
    expect(printed).toHaveLength(0)
  })

  it('409 copy-unlinked-unacknowledged（開いた後に取り消された）：版を読み直して、付けたチェックを外し、足りないチェックを出す。確かめ直して刷れる', async () => {
    const { server, d } = await printOf([record('r-1', { versions: [version('今', { quotations: [unlinked('a', 'HbA1c', '7.4'), labQuote('b', '随時血糖', '182')] })] })])()
    fireEvent.click(checks(d)[0]!)
    server.prints = [
      () => {
        server.records[0]!.versions[0]!.quotations = [unlinked('a', 'HbA1c', '7.4'), unlinked('b', '随時血糖', '182')]
        return problem(409, 'copy-unlinked-unacknowledged', { quotationIds: ['q-b'] })
      },
    ]
    run(d)
    await waitText('刷る内容が変わりました。もう一度確かめてください。')
    await waitFor(() => expect(checks(printDialog()!)).toHaveLength(2))
    const now = printDialog()!
    expect(checks(now).map((b) => b.checked)).toEqual([false, false])
    expect(pressable(runButton(now))).toBe(false)
    expect(printed).toHaveLength(0)
    expect(server.printCalls()).toHaveLength(1)
    for (const b of checks(now)) fireEvent.click(b)
    run(now)
    await waitFor(() => expect(printed).toHaveLength(1))
    expect([...(server.printCalls()[1]!.body.acknowledgedUnlinkedQuotationIds as string[])].sort()).toEqual(['q-a', 'q-b'])
  })

  it('503 quotation-source-unreadable：元を読めないので印刷できないと出す', async () => {
    const { server, d } = await printOf(twoQuotes())()
    server.prints = [() => problem(503, 'quotation-source-unreadable')]
    run(d)
    await waitText('引用した検査結果の元を読めないため、この版を印刷できません。')
    expect(printed).toHaveLength(0)
    expect(papersOnPage()).toEqual([])
  })

  it('403 access-reason-required：開く理由を選ぶと、同じ本文に理由を添えて送り直し、刷れる', async () => {
    const { server, d } = await printOf([record('r-1')])()
    server.prints = [() => problem(403, 'access-reason-required')]
    run(d)
    const reason = await screen.findByRole('dialog', { name: /この患者を開く理由を選んでください/ })
    expect(printed).toHaveLength(0)
    fireEvent.click(within(reason).getByRole('radio', { name: /その他/ }))
    fireEvent.click(within(reason).getByRole('button', { name: /開く/ }))
    await waitFor(() => expect(server.printCalls()).toHaveLength(2))
    expect(server.printCalls()[1]!.body).toEqual({ ...server.printCalls()[0]!.body, accessReason: 'other' })
    await waitFor(() => expect(printed).toHaveLength(1))
  })

  it('409 record-context-mismatch（患者・受付が記録と合わない）：自動でも手でも送り直せない。紙を出さず、知らせる', async () => {
    const { server, d } = await printOf([record('r-1')])()
    server.prints = [() => problem(409, 'record-context-mismatch')]
    run(d)
    await waitFor(() => expect(alerts()).not.toBe(''))
    await settle()
    expect(server.printCalls()).toHaveLength(1)
    expect(screen.queryByRole('button', { name: /もう一度試す/ })).toBeNull()
    const still = printDialog()
    expect(still === null ? false : pressable(runButton(still))).toBe(false)
    expect(printed).toHaveLength(0)
    expect(papersOnPage()).toEqual([])
    expect(screenText()).not.toContain(squeeze(UNKNOWN))
  })

  it.each([['権限がない（403）', () => problem(403, 'forbidden')], ['ない版（404）', () => new Response('', { status: 404 })], ['入力が不正（400）', () => problem(400, 'validation')]])('%s：紙を出さず、知らせを出す。勝手に送り直さない', async (_, reply) => {
    const { server, d } = await printOf([record('r-1')])()
    server.prints = [reply]
    run(d)
    await waitFor(() => expect(alerts()).not.toBe(''))
    await settle()
    expect(server.printCalls()).toHaveLength(1)
    expect(printed).toHaveLength(0)
    expect(papersOnPage()).toEqual([])
  })
})

describe('#550 E1 印刷の記録ができたか分からないとき', () => {
  it.each([['応答がない', () => Promise.reject(new TypeError('Failed to fetch'))], ['500', () => new Response('', { status: 500 })]] as const)('%s：できていないと言い切らず、［もう一度試す］が同じ本文を送る', async (_, reply) => {
    const { server, d } = await printOf([record('r-1', { versions: [version('今', { quotations: [unlinked('a', 'HbA1c', '7.4')] })] })])()
    fireEvent.click(checks(d)[0]!)
    server.prints = [reply]
    run(d, '開示の求め')
    await waitText(UNKNOWN)
    expect(screenText()).not.toMatch(/印刷していません|記録していません|印刷できませんでした/)
    expect(printed).toHaveLength(0)
    fireEvent.click(within(printDialog()!).getByRole('button', { name: 'もう一度試す' }))
    await waitFor(() => expect(printed).toHaveLength(1))
    expect(server.printCalls()).toHaveLength(2)
    expect(server.printCalls()[1]!.path).toBe(server.printCalls()[0]!.path)
    expect(server.printCalls()[1]!.body).toEqual(server.printCalls()[0]!.body)
    expect(printed[0]!.papers).toEqual(['r-1-v1'])
    expect(screenText()).not.toContain(squeeze(UNKNOWN))
  })

  it.each([
    ['符号のない 400', () => new Response('', { status: 400 })],
    ['403', () => problem(403, 'forbidden')],
    ['404', () => new Response('', { status: 404 })],
    ['409 lab-result-unreviewed', () => problem(409, 'lab-result-unreviewed', { quotationIds: ['q-a'] })],
    ['409 record-context-mismatch', () => problem(409, 'record-context-mismatch')],
  ] as const)('［もう一度試す］が %s で断られても、最初の記録が「ない」とは言わない。紙は出さない', async (_, reply) => {
    const { server, d } = await printOf([record('r-1', { versions: [version('今', { quotations: [labQuote('a', 'HbA1c', '7.4')] })] })])()
    server.prints = [() => Promise.reject(new TypeError('Failed to fetch')), reply]
    run(d)
    await waitText(UNKNOWN)
    fireEvent.click(within(printDialog()!).getByRole('button', { name: 'もう一度試す' }))
    await waitFor(() => expect(server.printCalls()).toHaveLength(2))
    await settle()
    expect(alerts()).not.toBe('')
    expect(screenText()).not.toMatch(/印刷していません|記録していません|記録はできていません/)
    expect(printed).toHaveLength(0)
    expect(papersOnPage()).toEqual([])
  })

  it.each(['ボタン', 'Escape'])('応答を待つ間も、%sで閉じられる', async (how) => {
    const { server, d } = await printOf([record('r-1')])()
    const wait = held()
    server.prints = [wait.reply]
    run(d)
    await waitFor(() => expect(wait.waiting()).toBe(1))
    if (how === 'Escape') fireEvent.keyDown(document.activeElement ?? d, { key: 'Escape' })
    else await closeDialog()
    await waitFor(() => expect(printDialog()).toBeNull())
    expect(document.activeElement).not.toBe(document.body)
  })
})

describe('#550 E1 印刷できたとき：応答の紙だけを、1回だけ刷る', () => {
  it('印刷の画面を開いた時点で、すべてのページの頭・本文・下が、応答の文字のまま置かれている。タグの形の文字は文字として出す。画面の外（別の要素）に置き、処方箋の要素は空', async () => {
    const { server, d } = await printOf([record('n-1', { recordType: 'nutrition_guidance' })], 'n-1')()
    server.pages = 3
    let html = ''
    let within1 = false
    const real = window.print
    window.print = () => {
      const paper = [...document.body.children].filter((e) => e.textContent?.includes('紙の印'))
      html = squeeze(paper.map((e) => e.textContent).join('|'))
      within1 = paper.some((e) => e.querySelector('nav, main, [role="dialog"], b') !== null)
      real.call(window)
    }
    run(d)
    await waitFor(() => expect(printed).toHaveLength(1))
    const pages = (paperOf(server.records[0]!, 1, 3).pages as Json[]).map((p) => [p.title, p.versionText, p1.name, p.birthDateText, p.copyText, p.referenceText, p.issuedText, p.pageText] as string[])
    for (const t of pages.flat()) expect(html).toContain(squeeze(t))
    expect(html.split(squeeze(pages[0]![0]!))).toHaveLength(4)
    expect(html.split(squeeze(LITERAL))).toHaveLength(4)
    expect(html.split('※出所が訂正された')).toHaveLength(4)
    expect(within1).toBe(false)
    expect(printed[0]).toEqual({ papers: ['n-1-v1'], slip: '' })
  })

  it('二重に送った：［印刷する］の素早い2回押し（応答の前）でも、印刷の記録は1つ、印刷の画面も1回', async () => {
    const { server, d } = await printOf([record('r-1')])()
    const wait = held()
    server.prints = [wait.reply, wait.reply]
    choosePurpose(d)
    const b = runButton(d)!
    act(() => {
      b.click()
      b.click()
    })
    await settle(150)
    if (b.isConnected) fireEvent.click(b)
    await settle()
    expect(server.printCalls()).toHaveLength(1)
    await wait.release(server.created(server.printCalls()[0]!.path))
    expect(printed).toHaveLength(1)
  })

  it('二重に送った：応答が返った直後（150ms 後）の2回目の押しでも、もう1つ記録しない', async () => {
    const { server, d } = await printOf([record('r-1')])()
    choosePurpose(d)
    const b = runButton(d)!
    fireEvent.click(b)
    await waitFor(() => expect(printed).toHaveLength(1))
    await settle(150)
    if (b.isConnected) fireEvent.click(b)
    await settle()
    expect(server.printCalls()).toHaveLength(1)
    expect(printed).toHaveLength(1)
  })

  it('印刷の画面を閉じた（刷った・やめた）ら、紙の中身を捨て、フォーカスが見失われない。もう一度刷るときは、新しい記録になる', async () => {
    const { server, d } = await printOf([record('r-1')])()
    run(d)
    await waitFor(() => expect(printed).toHaveLength(1))
    await afterPrint()
    expect(papersOnPage()).toEqual([])
    expect(document.activeElement).not.toBe(document.body)
    await closeDialog()
    run(await openPrint('r-1', 1))
    await waitFor(() => expect(printed).toHaveLength(2))
    expect(server.printCalls()).toHaveLength(2)
  })

  it('読めない応答（紙の形でない 201）は、刷らず、記録ができたかは言い切らない', async () => {
    const { server, d } = await printOf([record('r-1')])()
    server.prints = [() => json({ printId: 'x', printedAt: '2026-12-26T01:31:00Z' }, 201)]
    run(d)
    await waitFor(() => expect(alerts()).not.toBe(''))
    expect(printed).toHaveLength(0)
    expect(screenText()).not.toMatch(/印刷していません|記録していません/)
  })

  it('刷れるのは医師の操作だけで、開いただけ・版を見ただけでは、印刷の記録も印刷の画面も起きない', async () => {
    const { server } = await printOf([record('r-1')])()
    await settle()
    expect(server.printCalls()).toHaveLength(0)
    expect(printed).toHaveLength(0)
    expect(physician.roles).toEqual(['physician'])
  })
})
