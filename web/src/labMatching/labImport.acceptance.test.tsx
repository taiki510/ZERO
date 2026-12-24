// 検査結果の取り込みの画面 LI1（#713、リスクA。docs/specs/lab-results-import.md 13.3・13.4）の受入テスト。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。架空のデータだけを使う。
// 拒否の符号は LabResultsEndpoints.cs の RejectionTitle、欄の名前は LabResultFileReader.cs と LabReportCorrections.cs から写した（LI-V8）。
import { cleanup, configure, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import * as kit from './testkit.test'
import { admin, button, clerk, deferred, dietitian, importedRow, importResult, isImport, json, lost, main, nav, navText, nurse, openImport, press, problem, rejectedRow, screenText, seen, settle, show, squeeze, world, type Json, type World } from './testkit.test'

configure({ asyncUtilTimeout: 3000 })
vi.setConfig({ testTimeout: 20000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const NOT_IMPORTED = '取り込めませんでした。このファイルの結果は、1件も取り込まれていません。'
const URGENT = '緊急の結果は、検査会社からの連絡で別に扱ってください。'
const ASK = '検査会社に確かめ、直したファイルを取り込んでください。'
const UNKNOWN = '取り込みが終わったか、確かめられませんでした'

const csv = (name = 'zlr-20261222-01.csv') => new File(['架空の中身'], name, { type: 'text/csv' })
async function chooseFile(file: File) {
  const input = document.querySelector<HTMLInputElement>('input[type=file]')
  expect(input, 'ファイルの欄').not.toBeNull()
  fireEvent.change(input!, { target: { files: [file] } })
  await settle()
}
async function importWith(on: World['on'], over: Partial<World> = {}) {
  const w = world({ ...over, on })
  const { calls } = show(w)
  await openImport()
  await chooseFile(csv())
  await press('取り込む', main())
  return { w, calls }
}
const rejection = (code: string, extra: Json = {}, status = 400) => problem(status, code, { code, ...extra })
const reject = (code: string, extra: Json = {}, status = 400) => importWith((c) => (isImport(c) ? rejection(code, extra, status) : undefined))
/** 「取り込みの結果」の区画の文字（見出しから、次の見出し「これまでの取り込み」の前まで）。 */
function resultText(): string {
  const text = squeeze(main().textContent)
  const from = text.indexOf('取り込みの結果')
  expect(from, '見出し「取り込みの結果」').toBeGreaterThanOrEqual(0)
  const to = text.indexOf('これまでの取り込み', from)
  return text.slice(from, to < 0 ? undefined : to)
}
const requestIds = (calls: kit.Call[]) => calls.filter(isImport).map((c) => c.form?.get('requestId'))

describe('REQ-601：取り込みの結果と、照合できなかった件数', () => {
  it('取り込むと件数の内訳を出し、照合できなかった件数を注意で出して一覧へ導く。確かめの窓は出さず、フォーカスは結果の見出しへ移り、左の列の件数も変わる', async () => {
    const reports = [kit.urgentReport(), kit.mixedReport(), kit.cleanReport()]
    const { calls } = await importWith((c) => {
      if (!isImport(c)) return undefined
      reports.push(kit.report('r-new', 'K-NEW-1', kit.fileOf(kit.p1)))
      return json(importResult(), 201)
    }, { reports })
    await seen('取り込みました（15:20）。', resultText)
    for (const text of ['zlr-20261222-01.csv', '報告12件：自動で結び付いた8件、照合できなかった2件、訂正1件、取り込み済み1件', '照合できなかった結果が2件あります。', 'どの患者にも結び付いていないので、医師には届いていません。', '一覧には、前からのものと合わせて4件あります（うち検査会社の緊急の印あり1件）。'])
      await seen(text, resultText)
    expect(screen.queryByRole('dialog')).toBeNull()
    await waitFor(() => expect(document.activeElement).toBe(within(main()).getByRole('heading', { name: '取り込みの結果' })))
    await waitFor(() => expect(navText()).toContain('照合できなかった結果（4件。緊急の印1件）'))
    const [sent] = calls.filter(isImport)
    expect((sent!.form!.get('file') as File).name).toBe('zlr-20261222-01.csv')
    expect([...sent!.form!.keys()].sort()).toEqual(['file', 'requestId'])
    await press('照合できなかった結果を開く', main())
    expect(await screen.findByRole('heading', { name: /^照合できなかった結果/, level: 1 })).toBeTruthy()
  })

  it('緊急の印のある結果をすぐ結び付けられないときに、医師に知らせるよう添える（PR #1091 臨床安全 R4）', async () => {
    await importWith((c) => (isImport(c) ? json(importResult(), 201) : undefined))
    await waitFor(() => expect(resultText()).toMatch(/医師に知らせて/))
  })

  it('照合できなかった報告が0件なら注意を出さない。前からのものがあれば、残っている件数と一覧を開く操作を出す', async () => {
    await importWith((c) => (isImport(c) ? json(importResult({ unmatchedCount: 0, linkedCount: 10 }), 201) : undefined))
    await seen('一覧には、前からのものが4件残っています。', resultText)
    expect(resultText()).not.toContain('医師には届いていません')
    expect(button('照合できなかった結果を開く', main())).toBeTruthy()
  })

  it('取り込み済み（200）は、先に取り込んだ職員と日時を出し、今回は足していないと書く。一覧に残っている件数と一覧を開く操作も出す（臨床安全 R5）', async () => {
    await importWith((c) => (isImport(c) ? json(importResult({ alreadyImported: true, importedBy: kit.other, importedAt: '2026-12-22T00:20:00Z' })) : undefined))
    await seen('このファイルは、2026/12/22 09:20 に架空 美咲が取り込み済みです。今回は何も足していません。', resultText)
    await waitFor(() => expect(resultText()).toMatch(/4件.*緊急.*1件/))
    expect(resultText()).not.toContain('取り込みました（')
    expect(button('照合できなかった結果を開く', main())).toBeTruthy()
  })

  it('ファイルを選ぶまで［取り込む］を押せない。1 MiB と、1行でも誤りがあれば全部を取り込まないことを先に書く', async () => {
    show(world())
    await openImport()
    expect(button('取り込む', main()).disabled).toBe(true)
    await seen('1 MiB までのファイルを1つ選びます。1行でも誤りがあれば、ファイルの全部を取り込みません。')
    await chooseFile(csv('zlr-a.csv'))
    await seen('zlr-a.csv')
    expect(button('取り込む', main()).disabled).toBe(false)
  })
})

describe('REQ-601・LI-V8：拒んだ理由（どの符号でも5つの段。英語の符号・欄の名前を出さない）', () => {
  const codes: [string, string, string][] = [
    ['file-too-large', 'ファイルが 1 MiB を超えています', ASK],
    ['file-empty', 'ファイルの中身が空です', 'ファイルを選び直してください。'],
    ['file-missing', 'ファイルが届きませんでした', 'ファイルを選び直してください。'],
    ['file-name-invalid', 'ファイルの名前が長すぎるか、使えない文字があります', 'ファイルの名前を変えて、選び直してください。'],
    ['multipart-invalid', 'ファイルを受け取れませんでした', 'ファイルを選び直して、もう一度取り込んでください。'],
    ['encoding-invalid', '文字の形式（UTF-8）が違います', ASK],
    ['trailer-missing', 'ファイルが途中で切れています（終わりの行がない）', '検査会社から受け取り直して、取り込んでください。'],
    ['trailer-count-mismatch', '結果の行の数が、ファイルに書かれた数と違います', '検査会社から受け取り直して、取り込んでください。'],
    ['empty-line', '空の行があります', ASK],
    ['format-unknown', '検査結果のファイルではないか、読めない形式です', '選んだファイルを確かめてください。正しければ、検査会社に確かめてください。'],
    ['format-version-unsupported', '形式の版が違います', '選んだファイルを確かめてください。正しければ、検査会社に確かめてください。'],
    ['field-count', '欄の数が違います', ASK],
    ['field-invalid', '決まりに合わない欄があります', ASK],
    ['too-many-rows', '行が多すぎます', '検査会社に、分けて送るよう頼んでください。'],
    ['line-too-long', '長すぎる行があります', ASK],
    ['too-many-reports', '報告が多すぎます', '検査会社に、分けて送るよう頼んでください。'],
    ['report-inconsistent', '同じ受付番号の行で、患者か日付が食い違っています', ASK],
    ['duplicate-item', '同じ受付番号に、同じ項目が2回あります', ASK],
    ['source-unknown', '登録していない検査会社のファイルです', 'ファイルが正しければ、検査会社の登録を管理者に頼んでください。'],
    ['source-inactive', '「使わない」にした検査会社のファイルです', 'ファイルが正しければ、管理者に確かめてください。'],
    ['new-code-x', '不明な理由（new-code-x）', ASK],
  ]
  it.each(codes)('%s：1件も取り込まれていないこと・理由・次にすること・緊急の結果の扱いを出す', async (code, reason, next) => {
    await reject(code, {}, code === 'file-too-large' ? 413 : 400)
    await seen(NOT_IMPORTED, resultText)
    const text = resultText()
    expect(text).toContain(squeeze(`理由：${reason}`))
    expect(text).toContain(squeeze(`次にすること：${next}`))
    expect(text).toContain(squeeze(URGENT))
    if (code !== 'new-code-x') expect(text).not.toContain(code)
    expect(text).not.toContain('取り込みました（')
    expect(within(main()).queryByRole('button', { name: /の報告を開く/ })).toBeNull()
  })

  const corrections: [string, Json, string, string][] = [
    ['report-identity-changed', { line: 14, field: 'birthDate' }, 'の訂正で、患者・検体の情報（生年月日）が前の報告と違います（14行目）', `${ASK}検体の取り違えの疑いがあります。`],
    ['report-identity-changed', { line: 14, field: 'collectedOn' }, 'の訂正で、患者・検体の情報（採取日）が前の報告と違います（14行目）', `${ASK}検体の取り違えの疑いがあります。`],
    ['report-item-missing', { line: 12, field: 'itemCode' }, 'の訂正に、前の報告にあった項目がありません', ASK],
    ['report-date-regressed', { line: 12, field: 'reportedOn' }, 'の訂正の届いた日が、前の報告より古くなっています', `${ASK}古い報告が後から届いたことがあります。`],
  ]
  it.each(corrections)('訂正の拒否 %s（%o）：受付番号と、ほかの結果も入っていないことを出し、その報告を開ける', async (code, extra, reason, next) => {
    const r = kit.report('r-old', 'K-20261214-0031', kit.fileOf(kit.p3), { links: [kit.link(kit.p3, { method: 'auto' })] })
    const { calls } = await importWith((c) => (isImport(c) ? rejection(code, { ...extra, accessionNo: r.accessionNo }) : undefined), { reports: [r] })
    await seen(NOT_IMPORTED, resultText)
    const text = resultText()
    expect(text).toContain(squeeze(`理由：受付番号K-20261214-0031${reason}`))
    for (const part of next.split('。').filter((x) => x !== '')) expect(text).toContain(squeeze(`${part}。`))
    expect(text).toContain(squeeze(URGENT))
    expect(text).not.toMatch(/report-|collectedOn|reportedOn|itemCode|birthDate|不明な欄/)
    if (code === 'report-item-missing') expect(text).not.toMatch(/行目|項目の符号/) // 誤った行・欄を指さない（コード R1）
    await press(/受付番号 ?K-20261214-0031 ?の報告を開く/, main())
    await kit.reportHeading()
    await seen('架空 冬美')
    // 受付番号は本文で送り、URL に入れない（PR #1091 セキュリティ R3）
    const [found] = calls.filter((c) => c.path === '/api/lab-reports/search')
    expect(found!.body).toEqual({ accessionNo: 'K-20261214-0031' })
    expect(calls.some((c) => c.url.includes('K-20261214-0031'))).toBe(false)
    expect(kit.kept()).not.toContain('K-20261214-0031')
  })

  const fields: [string, string][] = [
    ['recordType', '行の種類'], ['format', '形式'], ['formatVersion', '形式の版'], ['sourceCode', '検査会社の符号'], ['senderBatchId', '送信の番号'], ['createdAt', '作成日時'], ['accessionNo', '受付番号'],
    ['orderRef', '指示の番号'], ['patientNumber', '患者ID'], ['subjectName', '氏名'], ['subjectNameKana', 'カナ'], ['birthDate', '生年月日'], ['sex', '性別'], ['collectionDate', '採取日'], ['reportDate', '届いた日'],
    ['itemCode', '項目の符号'], ['itemName', '項目の名前'], ['valueKind', '値の種類'], ['value', '値'], ['unit', '単位'], ['referenceLow', '基準範囲の下限'], ['referenceHigh', '基準範囲の上限'], ['referenceText', '基準範囲の文字'],
    ['labFlag', '検査会社の印'], ['resultRowCount', '結果の行の数'], ['collectedOn', '採取日'], ['reportedOn', '届いた日'], ['newField', '不明な欄（newField）'],
  ]
  it.each(fields)('欄の名前 %s は「%s」と出す（結果と、これまでの取り込みの両方）', async (field, label) => {
    await importWith((c) => (isImport(c) ? rejection('field-invalid', { line: 12, field }) : undefined), { imports: [rejectedRow({ code: 'field-invalid', line: 12, field, accessionNo: null })] })
    await seen(`決まりに合わない欄があります（12行目の「${label}」）`, resultText)
    if (field !== 'newField') expect(screenText()).not.toMatch(new RegExp(`${field}|不明な欄`))
    const row = kit.rows().find((r) => r.textContent.includes('取り込めなかった'))
    expect(squeeze(row?.textContent)).toContain(label)
  })
})

describe('REQ-601・LI-V9：取り込みの結果が分からないとき（HZ-522 のうち、二重の取り込みの画面の側）', () => {
  it('入り終えた後に通信が切れたら、「1件も取り込まれていない」と言わず、もう一度取り込んでよいことを出す。同じ requestId・同じファイルで送り直し、取り込み済みと出る', async () => {
    let done = false
    const { calls } = await importWith((c) => {
      if (!isImport(c)) return undefined
      if (done) return json(importResult({ alreadyImported: true }))
      done = true
      return lost()
    })
    await seen(`${UNKNOWN}（通信が切れました）。`, resultText)
    await seen('ファイルの一部だけが入ることはありません。［もう一度取り込む］を押してください。すでに入っていた場合も、二重には入りません。', resultText)
    expect(screenText()).not.toContain('1件も取り込まれていません')
    await press('もう一度取り込む', main())
    await seen('取り込み済みです。今回は何も足していません。', resultText)
    expect(screenText()).not.toContain(UNKNOWN)
    const ids = requestIds(calls)
    expect(ids).toHaveLength(2)
    expect(ids[1]).toBe(ids[0])
    const files = calls.filter(isImport).map((c) => (c.form!.get('file') as File).name)
    expect(files[1]).toBe(files[0])
  })

  it.each([500, 503])('%i も同じ文にし、「通信が切れました」とは書かない', async (status) => {
    await importWith((c) => (isImport(c) ? problem(status, 'x') : undefined))
    await seen(`${UNKNOWN}。`, resultText)
    expect(resultText()).not.toMatch(/通信が切れました|1件も取り込まれていません/)
    expect(button('もう一度取り込む', main())).toBeTruthy()
  })

  it('ファイルを選び直したら、新しい requestId で送る。409 request-id-reused なら選び直すよう出す', async () => {
    const { calls } = await importWith((c) => (isImport(c) ? problem(409, 'request-id-reused') : undefined))
    await seen('取り込めませんでした。ファイルを選び直してください。', resultText)
    await chooseFile(csv('zlr-other.csv'))
    await press('取り込む', main())
    const ids = requestIds(calls)
    expect(ids).toHaveLength(2)
    expect(ids[1]).not.toBe(ids[0])
  })

  it('取り込んでいる間は二度押せず、1回だけ送る', async () => {
    const wait = deferred()
    const { calls } = await importWith((c) => (isImport(c) ? wait.promise : undefined))
    await seen('取り込んでいます…')
    const b = within(main()).queryByRole<HTMLButtonElement>('button', { name: '取り込む' })
    if (b !== null) fireEvent.click(b)
    await settle()
    expect(calls.filter(isImport)).toHaveLength(1)
    await wait.resolve(json(importResult(), 201))
    await seen('取り込みました（15:20）。')
  })

  it('取り込み中に別の画面へ移っても要求を取り消さず、終わった取り込みが、戻ったときの「これまでの取り込み」に残る（PR #1091 セキュリティ R4）', async () => {
    const wait = deferred()
    const { w, calls } = await importWith((c) => (isImport(c) ? wait.promise : undefined))
    fireEvent.click(within(nav()).getByRole('button', { name: '患者を探す（F2）' }))
    await screen.findByRole('heading', { name: '患者を探す' })
    expect(calls.find(isImport)!.signal?.aborted ?? false).toBe(false)
    w.imports = [importedRow({ importId: 'imp-new', fileName: 'zlr-20261222-01.csv' }), ...w.imports]
    await wait.resolve(json(importResult(), 201))
    expect(calls.find(isImport)!.signal?.aborted ?? false).toBe(false)
    await openImport()
    await waitFor(() => expect(kit.rows().some((r) => r.textContent.includes('zlr-20261222-01.csv'))).toBe(true))
  })
})

describe('REQ-601：これまでの取り込み（次の職員に、入っていないファイルを伝える）', () => {
  it('取り込めなかった行も同じ並びに出し、日時・職員・理由・受付番号を書く。20件まで読む', async () => {
    const { calls } = show(world({ imports: [rejectedRow({ field: 'collectedOn' }), rejectedRow({ rejectionId: 'rej-8', code: 'report-date-regressed', field: 'reportedOn', accessionNo: 'K-20261205-0008' }), rejectedRow({ rejectionId: 'rej-7', code: 'report-item-missing', field: 'itemCode', accessionNo: 'K-20261205-0009' }), importedRow()] }))
    await openImport()
    await waitFor(() => expect(kit.rows()).toHaveLength(4))
    const text = kit.rows().map((r) => squeeze(r.textContent))
    for (const part of ['09:12', '架空美咲', '取り込めなかった', 'K-20261205-0007', '採取日']) expect(text[0]).toContain(part)
    expect(text[1]).toContain('K-20261205-0008')
    expect(text[1]).toContain('届いた日')
    expect(text[2]).toContain('K-20261205-0009')
    expect(text[2]).not.toMatch(/14行目|項目の符号/)
    for (const part of ['16:40', '架空花子', '取り込んだ', 'zlr-20261221-02.csv', '18件', '17件', '1件']) expect(text[3]).toContain(part)
    expect(screenText()).not.toMatch(/report-|collectedOn|reportedOn|itemCode/)
    await seen('件数は、取り込んだときの数です')
    expect(calls.find((c) => c.path === '/api/lab-result-imports')!.query.get('limit')).toBe('20')
  })

  it('履歴を読めないときに、取り込みがなかったと読める文を出さない', async () => {
    show(world({ on: (c) => (c.path === '/api/lab-result-imports' ? problem(500, 'x') : undefined) }))
    await openImport()
    await waitFor(() => expect(screenText()).toMatch(/読み込め(ません|なかった)/))
    expect(screenText()).not.toMatch(/取り込みはありません|0件/)
  })
})

describe('権限：取り込み・照合の画面を出す職種', () => {
  it.each([['医事職員', clerk], ['看護師', nurse]] as const)('%s の左の列に2つの行き先が出る', async (_name, session) => {
    show(world(), session)
    expect(await within(nav()).findByRole('button', { name: '検査結果の取り込み' })).toBeTruthy()
    expect(await within(nav()).findByRole('button', { name: /^照合できなかった結果/ })).toBeTruthy()
  })

  it.each([['管理栄養士', dietitian], ['管理者', admin]] as const)('%s には出さず、件数も読まない', async (_name, session) => {
    const { calls } = show(world(), session)
    await settle(80)
    expect(navText()).not.toMatch(/検査結果の取り込み|照合できなかった結果/)
    expect(calls.some((c) => c.path.startsWith('/api/lab-re'))).toBe(false)
  })

  it('取り込みが 403 なら、取り込んだとも、確かめられないとも出さない', async () => {
    await importWith((c) => (isImport(c) ? problem(403, 'forbidden') : undefined))
    await waitFor(() => expect(screenText()).toMatch(/権限/))
    expect(screenText()).not.toContain('取り込みました（')
    expect(screenText()).not.toContain(UNKNOWN)
  })
})
