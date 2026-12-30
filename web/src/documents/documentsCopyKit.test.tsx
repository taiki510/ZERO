// 文書の写しの窓（#550 の残り。docs/specs/documents.md 6.8・20.8・20.10・20.13・26.5）の受入テストの部品。E2b の部品（documentsCounterKit.test.tsx）の台帳に、写しの印刷の口・写しの紙・
// 値が2件並ぶ欄（検査結果の一覧）を足した偽のサーバー（CopyDesk）と、窓を外から探す補助。実装より先に qa が書いた。架空の患者・職員・値だけを使う。
// 断る順・符号・紙の頭の文は、本物の API（DocumentService.Output.cs・DocumentRules.cs と、その試験 Issue550CopyPrintTests.cs・Issue550OutputRuleTests.cs）と設計メモ 6.8 から写した。
//
// 設計メモと見本（design/mocks/do-states.html の（6）・do-view.html）が決めていないので推測した点（合わせ込みは、このファイルだけで済む）：
// C1 写しの窓の目的は、窓の中のラジオボタン（見本）。値ごとのチェックは、その値の名前（HbA1c・LDL）と同じ段にある（checkOf）。
// C2 古い版（第1版）の写しを刷る入口は、どこにも書かれていない。版の行のボタン・版を選ぶ欄のどちらでも通るように探す（openOldCopy）。
// C3 印刷が終わると、写しの窓は閉じる（記録の版の印刷と同じ。20.11。文書の写しについては書かれていない）。完了の文は決めない。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it } from 'vitest'
import type { Session } from '../auth/session'
import { button, checks, choose, close, Counter, doctor, inWin, json, NOW, nurse, open, openWin, problem, pushBar, sourceOf, squeeze, tap, textOf, win, withValues, LITERAL, pause, printPost } from './documentsCounterKit.test'
import type { Call, Cell, Doc, Json, Source } from './documentsCounterKit.test'

export * from './documentsCounterKit.test'

/** 医師。検査結果の画面（［閉じて結果を開く］の先）を開く操作も持つ（本物の医師と同じ）。 */
export const physician: Session = { ...doctor, permissions: [...new Set([...doctor.permissions, 'record.history.read', 'record.history.read.view'])] }

type Copy = { documentId: string; version: number; printNumber: number; purpose: string; patientId: string }
/** 本文に付けられる目的の符号と、窓の言葉（6.8・20.10）。 */
export const PURPOSES = [['disclosure_request', '開示の求め'], ['referral', '紹介・情報提供'], ['other', 'その他']] as const
const slash = (iso: string) => iso.slice(0, 10).replaceAll('-', '/')

export class CopyDesk extends Counter {
  /** 検査結果の一覧の欄に並ぶ値（文書ごと）。 */
  labs = new Map<string, string[]>()
  /** 記録された写しの印刷。 */
  copies: Copy[] = []

  /** 検査結果の一覧の欄（LDL・クレアチニン）を足す。 */
  withLabs(id: string) {
    if (!this.sources.some((s) => s.sourceId === 'a-ldl')) {
      const hba1c = sourceOf(this, 'a-nov')
      const one = (sourceId: string, itemName: string, itemCode: string, value: string, unit: string): Source => ({ ...hba1c, sourceId, fieldKey: 'labs', itemName, itemCode, value, unit, reportId: `rep-${sourceId}` })
      this.sources.push(one('a-ldl', 'LDLコレステロール', '3F077', '142', 'mg/dL'), one('a-cre', 'クレアチニン', '3C015', '0.83', 'mg/dL'))
    }
    this.labs.set(id, ['a-ldl', 'a-cre'])
  }
  /** 病名の並ぶ欄（2型糖尿病）を足す。値でなく文を持つ（予診・検査だけを書ける部品の型に、病名の種類を当てはめる）。 */
  withDisease(id: string) {
    this.sources.push({ ...sourceOf(this, 'a-nov'), sourceId: 'dis-1', fieldKey: 'labs', sourceKind: 'disease' as Source['sourceKind'], itemCode: null, itemName: '2型糖尿病', value: '', unit: '', reportId: null })
    this.labs.set(id, [...(this.labs.get(id) ?? []), 'dis-1'])
  }
  protected override sourceBody(s: Source): Json {
    const body = super.sourceBody(s)
    return s.sourceId === 'dis-1' ? { ...body, value: null, unit: null, text: '2型糖尿病（架空の病名）', collectedOn: null, currentValue: null } : body
  }
  private listed =(documentId: string) => (this.labs.get(documentId) ?? []).map((id) => sourceOf(this, id))
  protected override used(d: Doc, cells?: Record<string, Cell>): Source[] {
    return [...super.used(d, cells), ...this.listed(d.documentId)]
  }
  override fields(d: Doc): Json[] {
    const list = this.listed(d.documentId)
    if (list.length === 0) return super.fields(d)
    return [...super.fields(d), { fieldKey: 'labs', kind: 'lab_list', label: '検査結果の一覧', role: null, required: false, unitText: null, valueOrigin: null, sources: list.map((s) => this.sourceBody(s)) }]
  }

  /** 紙の頭の、版の状態（取消を先に見る。6.8・7.4）。 */
  stateText(d: Doc, n: number): string {
    const { cancelled } = this.fact(d)
    const last = this.latest(d)
    if (cancelled !== null) return `取消（${slash(cancelled.at)}${n === last ? '' : `。この版は第${last}版に置き換え`}）`
    return n === last ? '最新' : `訂正済み（第${last}版に置き換え）`
  }
  /** 写しの紙。欄の状態の段（※）と、登録の変化の文が付く。 */
  copyPaper(d: Doc, n: number, issued: { reference: string; mark: string }): Json {
    const base = this.paper(d, issued, n) as { pages: Json[] }
    const v = this.fact(d).versions.find((x) => x.number === n)!
    const states: Record<string, string> = { superseded: '※出所が訂正された', withdrawn: '※出所が取消された', unlinked: '※別の患者の値だった' }
    const line = (label: string, text: string, isState = false) => ({ label, text, isState })
    const values = this.used(d, v.cells).flatMap((s) => [
      line(s.itemName, `${s.value} ${s.unit}（${slash(s.date)} ${s.sourceKind === 'lab_result' ? '採取' : '測定'}）`),
      ...(states[s.state] === undefined ? [] : [line('', states[s.state]!, true)]),
      ...(s.blocked === null ? [] : [line('', '※取り込めていない訂正あり', true)]),
    ])
    const changed = this.changed(d, n).map((c) => (c === 'name' ? '氏名' : '生年月日'))
    const page = base.pages[0]!
    return {
      ...base,
      pages: [{ ...page, copyText: `写し　${this.stateText(d, n)}`, registrationChangeText: changed.length === 0 ? null : `※確定の後に、${changed.join('と')}の登録が変わった`, lines: [...(page.lines as Json[]), ...values] }],
    }
  }
  /** 写しの印刷の応答（患者と文書の ID はない）。 */
  copyBody = (d: Doc, number: number, n = this.latest(d), printedAt = NOW): Json => ({
    printId: `copy-${d.documentId}-${number}`, printNumber: number, printedAt, paper: this.copyPaper(d, n, { reference: this.reference(d, number), mark: `出力 2026/12/12〔${d.documentId}-v${n}#${number}〕` }),
  })

  /** 検査結果の画面の表（［閉じて結果を開く］の先。報告の見出しだけ。値の並びは空）。 */
  protected override exam(call: Call): Response {
    const patientId = /^\/api\/patients\/([^/]+)\/lab-results$/.exec(call.path)?.[1]
    if (patientId === undefined) return super.exam(call)
    const reports = this.sources.filter((s) => s.reportId !== null && s.patient.patientId === patientId && s.state !== 'unlinked')
    return json({ patientId, pendingCount: 0, series: [], reports: reports.map((s) => ({ reportId: s.reportId, collectedOn: s.date, reportedOn: s.date, source: { name: '架空検査センター' }, link: { linkNo: 1 }, reviewState: 'unreviewed', correctionState: 'none', followUps: [] })) })
  }

  protected override write(call: Call): Response {
    const b = call.body
    const at = /^\/api\/documents\/([^/]+)\/prints$/.exec(call.path)
    const d = this.docs.find((x) => x.documentId === at?.[1])
    if (at === null || d === undefined || b.printKind !== 'copy') return super.write(call)
    if (!this.physician) return problem(403, 'permission-denied')
    const seen = b.acknowledgedUnlinkedSourceIds
    if (typeof b.requestId !== 'string' || typeof b.versionId !== 'string' || !PURPOSES.some(([p]) => p === b.purpose) || b.acknowledgedDemographicsVersionId != null || (seen != null && !Array.isArray(seen))) return json({ status: 400, errors: {} }, 400)
    if (b.patientId !== d.patient.patientId || b.encounterId !== d.encounterId) return problem(409, 'document-context-mismatch')
    const no = this.refused(call)
    if (no !== null) return no
    const v = this.fact(d).versions.find((x) => `${d.documentId}-v${x.number}` === b.versionId)
    if (v === undefined) return new Response('', { status: 404 })
    const used = this.used(d, v.cells)
    if (used.some((s) => s.state === 'unknown')) return problem(503, 'document-source-unreadable')
    if (used.some((s) => s.state !== 'unlinked' && s.linkReviewMissing)) return problem(409, 'lab-result-unreviewed')
    const rows = used.filter((s) => s.state === 'unlinked').map((s) => `row-${s.sourceId}`).sort()
    if (JSON.stringify(rows) !== JSON.stringify([...((seen ?? []) as string[])].sort())) return problem(409, 'copy-unlinked-unacknowledged')
    const key = `${call.path}#${b.requestId}`
    const before = this.done.get(key)
    if (before !== undefined) {
      const again = this.copyBody(d, before.printNumber as number, v.number, before.printedAt as string)
      return JSON.stringify(again) === JSON.stringify(before) ? json(before) : problem(409, 'print-content-changed')
    }
    const number = this.fact(d).prints.length + this.copies.filter((c) => c.documentId === d.documentId).length + 1
    this.copies.push({ documentId: d.documentId, version: v.number, printNumber: number, purpose: b.purpose as string, patientId: b.patientId })
    const made = this.copyBody(d, number, v.number, this.tick())
    this.done.set(key, made)
    return json(made, 201)
  }
}

export const openCopyDesk = (session: Session, prepare: (c: CopyDesk) => void): CopyDesk => open([], session, (c) => prepare(c as CopyDesk), (s) => new CopyDesk(s)) as CopyDesk

/** DOC-V20 の版：別の患者の値だった2件（HbA1c と、検査結果の一覧の LDL）・出所が訂正された1件（体重）・変わっていない1件（クレアチニン）。 */
export const mixed = (c: CopyDesk, id = 'doc-1', title?: string, over: Partial<Doc> = {}) => {
  c.withLabs(id)
  c.put(withValues(id, over), title === undefined ? {} : { title })
  sourceOf(c, 'a-nov').state = 'unlinked'
  sourceOf(c, 'a-ldl').state = 'unlinked'
  sourceOf(c, 'w-today').state = 'superseded'
}

// ---- 窓 ----

export const COPY = '写しを印刷する'
export const CHANGED = '刷る内容が変わりました。もう一度確かめてください。'
export const UNKNOWN = '印刷の記録ができたか分かりません。紙は出ていません。'
/** 「できていない」と言い切る文。 */
export const DENIED = /印刷(の記録)?(は|を|も)(していません|できていません)|記録(して|されて|できて)いません|(写し|印刷)の記録はありません/
export const copyWin = () => win(/写しを印刷する/)
export const copyText = () => textOf(copyWin())
export const openCopy = () => openWin(COPY, copyWin)
export const runCopy = () => inWin(copyWin(), COPY)
export const again = () => inWin(copyWin(), 'もう一度試す')
export const pick = (label: string) => choose(copyWin(), label)
export const copyPost = (c: Call) => printPost(c) && c.body.printKind === 'copy'
/** その値の名前と同じ段にあるチェック（C1）。値ごとに分かれていなければ見つからない。 */
export function checkOf(name: string): HTMLInputElement {
  for (const x of checks(copyWin())) {
    for (let at = x.parentElement; at !== null && within(at).queryAllByRole('checkbox').length === 1; at = at.parentElement) if (squeeze(at.textContent).includes(squeeze(name))) return x
  }
  throw new Error(`写しの窓に「${name}」のチェックがない`)
}
/** いま出ている値ごとのチェックを全部付ける。 */
export const checkAll = () => { for (const x of checks(copyWin())) if (!x.checked) fireEvent.click(x) }
/** 送った行の ID（順は問わない）。 */
export const sentRows = (c: Call) => [...((c.body.acknowledgedUnlinkedSourceIds ?? []) as string[])].sort()
/** 窓を開き、目的を選び、あればチェックを全部付けるところまで。 */
export async function readyCopy(purpose = '開示の求め'): Promise<void> {
  await openCopy()
  pick(purpose)
  checkAll()
}
export const sendCopy = () => tap(runCopy(), '［写しを印刷する］')

/** 古い版の写しの窓を開く（C2）。版の行のボタンか、版を選ぶ欄を探し、なければ落ちる。 */
export async function openOldCopy(version: number): Promise<void> {
  const label = `第${version}版`
  const rowButton = () => screen.queryAllByRole('button', { name: /写し/ }).find((b) => {
    if (b.closest('[role="dialog"]') !== null) return false
    if (squeeze(b.textContent).includes(label) || (b.getAttribute('aria-label') ?? '').includes(label)) return true
    const text = squeeze(b.closest('li, tr, [role="listitem"], [role="row"]')?.textContent)
    return text.includes(label) && !text.includes(`第${version + 1}版の`)
  })
  const chooser = () => (['button', 'radio', 'tab', 'option', 'link'] as const).flatMap((r) => screen.queryAllByRole(r, { name: new RegExp(`第\\s*${version}\\s*版`) })).find((b) => b.closest('[role="dialog"]') === null)
  await waitFor(() => expect(rowButton() ?? chooser(), `古い版（${label}）の写しを刷る入口がない`).toBeDefined())
  const direct = rowButton()
  if (direct !== undefined) fireEvent.click(direct)
  else {
    const at = chooser()!
    if (at instanceof HTMLOptionElement) fireEvent.change(at.closest('select')!, { target: { value: at.value } })
    else fireEvent.click(at)
    await pause()
    await pushBar(COPY)
  }
  await waitFor(() => expect(copyWin(), '写しの窓が開かない').not.toBeNull())
  await pause()
}

// ---- 部品自身の試験 ----

afterEach(close)

describe('#550 写しの窓の受入テストの部品（偽のサーバー）', () => {
  const ask = async (c: CopyDesk, over: Json = {}) => {
    const r = await c.fetch('/api/documents/doc-1/prints', { method: 'POST', body: JSON.stringify({ patientId: 'p-1', encounterId: 'e-1', versionId: 'doc-1-v1', requestId: 'a', printKind: 'copy', purpose: 'referral', acknowledgedUnlinkedSourceIds: ['row-a-ldl', 'row-a-nov'], ...over }) })
    const text = await r.text()
    return { status: r.status, body: (text === '' ? {} : JSON.parse(text)) as Json }
  }
  const code = (r: { status: number; body: Json }) => [r.status, String(r.body.type).replace('urn:zero:problem:', '')]
  const lines = (body: Json) => ((body.paper as { pages: Json[] }).pages[0]!.lines as Json[]).map((l) => `${String(l.label)}|${String(l.text)}`)

  it('写しの印刷は本物と同じ順に断り、送り直しは中身が同じときだけ同じ紙を返す', async () => {
    const c = new CopyDesk(doctor)
    mixed(c)
    expect((await ask(c, { purpose: null })).status).toBe(400)
    expect((await ask(c, { acknowledgedDemographicsVersionId: 'v-p-1' })).status).toBe(400)
    expect(code(await ask(c, { patientId: 'p-2' }))).toEqual([409, 'document-context-mismatch'])
    expect((await ask(c, { versionId: 'doc-1-v9' })).status).toBe(404)
    for (const rows of [[], ['row-a-nov'], ['row-a-ldl', 'row-a-nov', 'row-w-today']]) expect(code(await ask(c, { acknowledgedUnlinkedSourceIds: rows }))).toEqual([409, 'copy-unlinked-unacknowledged'])
    sourceOf(c, 'a-cre').linkReviewMissing = true
    expect(code(await ask(c))).toEqual([409, 'lab-result-unreviewed'])
    sourceOf(c, 'w-today').state = 'unknown'
    expect(code(await ask(c))).toEqual([503, 'document-source-unreadable'])
    sourceOf(c, 'w-today').state = 'superseded'
    sourceOf(c, 'a-cre').linkReviewMissing = false
    expect(c.copies).toEqual([])
    const made = await ask(c)
    expect([made.status, made.body.printNumber, c.copies.length]).toEqual([201, 1, 1])
    expect(await ask(c)).toEqual({ ...made, status: 200 })
    sourceOf(c, 'a-cre').state = 'withdrawn'
    expect(code(await ask(c))).toEqual([409, 'print-content-changed'])
    expect(c.copies).toHaveLength(1)
    // 写しは交付にも、渡すための印刷にも数えない
    expect([c.fact(c.find('doc-1')).prints, c.counts('p-1').undelivered]).toEqual([[], 1])
    expect(code(await ask(Object.assign(new CopyDesk(nurse), { docs: c.docs })))).toEqual([403, 'permission-denied'])
  })

  it('写しの紙の頭に版の状態と登録の変化、値の下に欄の状態が付く。古い版・取消した文書・訂正中でも刷れる', async () => {
    const c = new CopyDesk(doctor)
    mixed(c)
    const first = await ask(c)
    expect(lines(first.body)).toEqual(['達成の目標|目標の文〔doc-1〕', `指導の内容|${LITERAL}`, '体重|58.4 kg（2026/12/12 測定）', '|※出所が訂正された', 'HbA1c（NGSP）|7.4 %（2026/11/20 採取）', '|※別の患者の値だった', 'LDLコレステロール|142 mg/dL（2026/11/20 採取）', '|※別の患者の値だった', 'クレアチニン|0.83 mg/dL（2026/11/20 採取）'])
    const head = async (requestId: string, over: Json = {}) => {
      const { pages } = (await ask(c, { requestId, ...over })).body.paper as { pages: Json[] }
      return [pages[0]!.versionText, pages[0]!.copyText, pages[0]!.registrationChangeText]
    }
    expect(await head('b')).toEqual(['第1版', '写し　最新', null])
    c.corrected('doc-1')
    c.rename('p-1', '仮名 春子', 'カメイ ハルコ')
    c.fixBirth('p-1', '1958-03-15')
    expect(await head('c')).toEqual(['第1版', '写し　訂正済み（第2版に置き換え）', '※確定の後に、氏名と生年月日の登録が変わった'])
    c.correcting('doc-1')
    expect(await head('d', { versionId: 'doc-1-v2' })).toEqual(['第2版', '写し　最新', '※確定の後に、氏名と生年月日の登録が変わった'])
    c.cancelledElsewhere('doc-1')
    expect((await head('e', { versionId: 'doc-1-v2' }))[1]).toBe('写し　取消（2026/12/12）')
    expect((await head('f'))[1]).toBe('写し　取消（2026/12/12。この版は第2版に置き換え）')
  })

  it('医師に返す版の中身と一覧の行に、一覧の欄の値も印の材料（行の ID・状態）つきで入る', () => {
    const c = new CopyDesk(doctor)
    mixed(c)
    const { version } = c.document(c.find('doc-1')) as { version: { fields: Json[] } }
    expect((version.fields.find((f) => f.fieldKey === 'labs')!.sources as Json[]).map((s) => [s.sourceRowId, s.sourceState])).toEqual([['row-a-ldl', 'unlinked'], ['row-a-cre', 'current']])
    const row = (c.list('p-1').documents as { versions: { sources: Json[] }[] }[])[0]!.versions[0]!
    expect(row.sources.map((s) => [s.fieldKey, s.sourceState])).toEqual([['weight', 'superseded'], ['hba1c', 'unlinked'], ['labs', 'unlinked'], ['labs', 'current']])
    expect(button(COPY)).toBeNull()
  })
})
