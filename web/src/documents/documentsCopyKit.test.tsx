// 文書の写しの窓（#550 の残り。docs/specs/documents.md 6.8・20.8・20.10・20.13・26.5）の受入テストの部品。E2b の部品（documentsCounterKit.test.tsx）の台帳に、写しの印刷の口・写しの紙・版の読みの copyPaper・
// 値が2件並ぶ欄（検査結果の一覧）・写しを刷った記録を足した偽のサーバー（CopyDesk）と、窓を外から探す補助。実装より先に qa が書いた。架空の患者・職員・値だけを使う。
// 断る順・符号・紙の頭の文と行の割り方は、本物（DocumentService.Output.cs・DocumentRules.cs・DocumentPaper.cs・PaperSheet.cs と、その試験 Issue550CopyPrintTests.cs・Issue550OutputRuleTests.cs）から写した。
// 窓の並び・文・入口は #550 の【画面の設計】写しの窓の追補、版の読みの形（documentId・patientId・copyPaper）と紙の照らし方は【相談への答え】architect で決まったもの。
//
// 推測した点（合わせ込みは、このファイルだけで済む）：
// C1 写しの窓の目的は、窓の中のラジオボタン（見本）。値ごとのチェックは、その値の名前（HbA1c・LDL）と同じ段にある（checkOf）。
// C2 窓の中の紙は、渡す紙の窓と同じ部品（PaperView。追補の7）で並ぶので、その1枚の印（data-record-sheet）で見つける（sheets）。
import { fireEvent, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it } from 'vitest'
import type { Session } from '../auth/session'
import { button, CARE, checks, choose, chosen, close, Counter, detailPane, doctor, inWin, json, NOW, nurse, open, openWin, pressable, problem, sourceOf, squeeze, tap, TEMPLATES, textOf, win, withValues, LITERAL, pause, printPost } from './documentsCounterKit.test'
import type { Call, Cell, Doc, Json, Source } from './documentsCounterKit.test'

export * from './documentsCounterKit.test'

/** 医師。検査結果の画面（［閉じて結果を開く］の先）を開く操作も持つ（本物の医師と同じ）。 */
export const physician: Session = { ...doctor, permissions: [...new Set([...doctor.permissions, 'record.history.read', 'record.history.read.view'])] }

type Copy = { documentId: string; version: number; printNumber: number; purpose: string; patientId: string; printedAt: string; printedByName: string }
/** 本文に付けられる目的の符号と、窓の言葉（6.8・20.10）。 */
export const PURPOSES = [['disclosure_request', '開示の求め'], ['referral', '紹介・情報提供'], ['other', 'その他']] as const
const slash = (iso: string) => iso.slice(0, 10).replaceAll('-', '/')
const kanji = (iso: string) => iso.split('-').map(Number).map((n, i) => `${n}${'年月日'[i]!}`).join('')

// ---- 紙の行（PaperSheet.cs と同じ割り方） ----

export type Line = { label: string; text: string; isState: boolean }
export type Page = { title: string; versionText: string; copyText: string; registrationChangeText: string | null; lines: Line[]; pageText: string; [key: string]: unknown }
export type Sheets = { layoutVersion: number; pageCount: number; pages: Page[] }
const state = (text: string) => ({ text, isState: true })
const plain = (text: string) => ({ text, isState: false })
const wide = (c: string) => (c < '\x80' && !'MWmw@%'.includes(c) ? 7 : 10)
/** 34字（半角は0.7字）で折り返す。 */
function wrap(text: string): string[] {
  return text.split('\n').flatMap((row) => {
    const rows = ['']
    let used = 0
    for (const c of row) {
      if (used + wide(c) > 340) {
        rows.push('')
        used = 0
      }
      rows[rows.length - 1] += c
      used += wide(c)
    }
    return rows
  })
}
/** 欄を順に並べ、perPage 段ごとに割る。欄の名前は最初の段だけで、ページをまたいだ欄には「（続き）」が付く。 */
function paginate(fields: readonly { label: string; texts: readonly { text: string; isState: boolean }[] }[], perPage: number): Line[][] {
  const pages: Line[][] = [[]]
  for (const { label, texts } of fields) {
    const rows = texts.flatMap((t) => wrap(t.text).map((text) => ({ ...t, text })))
    for (const [i, row] of (rows.length === 0 ? [plain('')] : rows).entries()) {
      if (pages.at(-1)!.length === perPage) pages.push([])
      pages.at(-1)!.push({ label: i === 0 ? label : pages.at(-1)!.length === 0 ? `${label}（続き）` : '', ...row })
    }
  }
  return pages
}
const DISEASE = '2型糖尿病（架空の病名）'
const FACILITY = '架空内科クリニック　架空県架空市架空町1丁目2番3号　架空ビル4階　電話 000-0000-0000'

export class CopyDesk extends Counter {
  /** 検査結果の一覧の欄に並ぶ値（文書ごと）。 */
  labs = new Map<string, string[]>()
  /** 記録された写しの印刷。 */
  copies: Copy[] = []
  /** 病名の版の変化が、転帰などの更新でなく訂正である（紙の「※」が分かれる）。 */
  diseaseCorrected = false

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
    return s.sourceId === 'dis-1' ? { ...body, value: null, unit: null, text: DISEASE, collectedOn: null, currentValue: null } : body
  }
  private listed = (documentId: string) => (this.labs.get(documentId) ?? []).map((id) => sourceOf(this, id))
  protected override used(d: Doc, cells?: Record<string, Cell>): Source[] {
    return [...super.used(d, cells), ...this.listed(d.documentId)]
  }
  override fields(d: Doc): Json[] {
    const list = this.listed(d.documentId)
    if (list.length === 0) return super.fields(d)
    return [...super.fields(d), { fieldKey: 'labs', kind: 'lab_list', label: '検査結果の一覧', role: null, required: false, unitText: null, valueOrigin: null, sources: list.map((s) => this.sourceBody(s)) }]
  }
  /** 写しを刷った記録を、別の医師が前に刷ったことにして足す。 */
  copiedBefore(documentId: string, version: number, purpose: string, printedAt: string, printedByName: string) {
    const d = this.find(documentId)
    this.copies.push({ documentId, version, printNumber: this.nextNumber(d), purpose, patientId: d.patient.patientId, printedAt, printedByName })
  }
  private nextNumber = (d: Doc) => this.fact(d).prints.length + this.copies.filter((c) => c.documentId === d.documentId).length + 1
  protected override copiesOf(d: Doc, version: number): Json[] {
    return this.copies.filter((c) => c.documentId === d.documentId && c.version === version).map(({ printNumber, purpose, printedAt, printedByName }) => ({ printNumber, purpose, printedAt, printedByName }))
  }

  // ---- 写しの紙 ----

  /** 紙の頭の、版の状態（取消を先に見る。6.8・7.4）。 */
  stateText(d: Doc, n: number): string {
    const { cancelled } = this.fact(d)
    const last = this.latest(d)
    if (cancelled !== null) return `取消（${slash(cancelled.at)}${n === last ? '' : `。この版は第${last}版に置き換え`}）`
    return n === last ? '最新' : `訂正済み（第${last}版に置き換え）`
  }
  /** 差し込みの1件の下に付く「※」（SourceStatesOf と同じ）。読めない元には付かない。取り込めていない訂正は、今の値か訂正された値にだけ付く。 */
  private sourceStates(s: Source) {
    const text = { superseded: s.sourceId === 'dis-1' && !this.diseaseCorrected ? '※新しい版に変わった' : '※出所が訂正された', withdrawn: '※出所が取消された', unlinked: '※別の患者の値だった', current: null, unknown: null }[s.state]
    return [...(text === null ? [] : [state(text)]), ...(s.blocked !== null && (s.state === 'current' || s.state === 'superseded') ? [state('※取り込めていない訂正あり')] : [])]
  }
  /** その欄の、写した元の変化の「※」。医師が確かめ終えた知らせの分も載る。文は種類ごとに1段。 */
  private copiedStates(d: Doc, cells: Record<string, Cell>, key: string) {
    const kinds = new Set(this.notices({ ...d, cells }).filter((n) => n.fieldKey === key).map((n) => String(n.kind)))
    return [...(kinds.has('copied_cancelled') ? [state('※写した元が取消された')] : []), ...(kinds.has('copied_superseded') ? [state('※写した元が訂正された')] : [])]
  }
  /**
   * 写しの紙。様式の欄を全部、順に刷る（空の欄は名前だけ）。issued がなければ、版の読みが返す紙（文書の番号と出力日時は null）。
   * 指導の内容は、E2b の部品と同じく HTML の形の文字にする。
   */
  copyPaper(d: Doc, n: number, issued: { reference: string; mark: string } | null): Sheets {
    const base = this.paper(d, issued, n) as { pages: Json[] }
    const { cells } = this.fact(d).versions.find((x) => x.number === n)!
    const dated = (s: Source) => `（${slash(s.date)} ${s.sourceKind === 'lab_result' ? '採取' : '測定'}）`
    const valueOf = (cell: Cell, unit: string | null) => {
      if (cell.value == null) return ''
      const s = this.sources.find((x) => x.sourceId === cell.source)
      return `${cell.value} ${unit ?? ''}${s !== undefined && s.value === cell.value ? dated(s) : cell.valueDate == null ? '（日付なし）' : `（${slash(cell.valueDate)}）`}`
    }
    const textOfField = (f: (typeof CARE)[number]): string => {
      const cell = cells[f.fieldKey] ?? {}
      if (f.kind === 'entry_date') return d.entryDate === null ? '' : kanji(d.entryDate)
      if (f.kind === 'plan_round') return d.planRound === null ? '' : d.planRound.kind === 'initial' ? '初回' : `継続（${d.planRound.number}回目）`
      if (f.choices !== undefined) return f.choices.map((c) => `${cell.selected?.includes(c.choiceKey) === true ? '■' : '□'}${c.label}`).join('　')
      if (f.kind === 'value') return valueOf(cell, f.unitText)
      if (f.kind === 'understood_check') return `${cell.checked === true ? '■' : '□'}患者が内容を理解したことを医師が確かめた`
      if (f.kind === 'physician') return d.author.name
      if (f.kind === 'facility') return FACILITY
      return f.fieldKey === 'guidance' ? (cell.text ?? LITERAL) : (cell.text ?? '')
    }
    const fields = TEMPLATES.find((t) => t.kind === d.kind)!.fields.filter((f) => f.kind !== 'patient_identity').map((f) => ({
      label: f.label, texts: [plain(textOfField(f)), ...this.sources.filter((s) => s.sourceId === cells[f.fieldKey]?.source).flatMap((s) => this.sourceStates(s)), ...this.copiedStates(d, cells, f.fieldKey)],
    }))
    const list = this.listed(d.documentId)
    if (list.length > 0) fields.push({ label: '検査結果の一覧', texts: list.flatMap((s) => [plain(s.sourceId === 'dis-1' ? DISEASE : `${s.itemName} ${s.value} ${s.unit}${dated(s)}`), ...this.sourceStates(s)]) })
    const changed = this.changed(d, n).map((c) => (c === 'name' ? '氏名' : '生年月日'))
    // 頭が高くなると段が減る（登録の変化の文と訂正版の文が両方あれば1段）
    const pages = paginate(fields, changed.length > 0 && n > 1 ? 39 : 40)
    return {
      layoutVersion: 1, pageCount: pages.length,
      pages: pages.map((lines, i) => ({
        ...(base.pages[0] as Page), copyText: `写し　${this.stateText(d, n)}`, registrationChangeText: changed.length === 0 ? null : `※確定の後に、${changed.join('と')}の登録が変わった`,
        correctionText: n > 1 ? `訂正版。この文書の前の版（第${n - 1}版まで）は使用しないでください。` : null, lines, pageText: `${pages.length}枚中${i + 1}枚目`,
      })),
    }
  }
  /** 写しの印刷の応答（患者と文書の ID はない）。 */
  copyBody = (d: Doc, number: number, n = this.latest(d), printedAt = NOW): Json => ({
    printId: `copy-${d.documentId}-${number}`, printNumber: number, printedAt, paper: this.copyPaper(d, n, { reference: this.reference(d, number), mark: `出力 2026/12/12〔${d.documentId}-v${n}#${number}〕` }),
  })
  /** 版の読み（GET …/versions/{versionId}）の応答。documentId・patientId・copyPaper は、この口だけが返す（文書の読み・一覧には入らない）。 */
  versionBody = (d: Doc, n = this.latest(d)): Json => ({
    ...this.content(d, this.fact(d).versions.find((x) => x.number === n)!), documentId: d.documentId, patientId: d.patient.patientId, copyPaper: this.copyPaper(d, n, null),
  })

  protected override read(call: Call): Response {
    const answer = super.read(call)
    const at = /^\/api\/documents\/([^/]+)\/versions\/[^/]+-v(\d+)$/.exec(call.path)
    return at === null || !answer.ok ? answer : json(this.versionBody(this.find(at[1]!), Number(at[2])))
  }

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
    const [number, printedAt] = [this.nextNumber(d), this.tick()]
    this.copies.push({ documentId: d.documentId, version: v.number, printNumber: number, purpose: b.purpose as string, patientId: b.patientId, printedAt, printedByName: this.session.displayName })
    const made = this.copyBody(d, number, v.number, printedAt)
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
/** 目標の文を長くして、紙をちょうど1枚に埋める（「※」が1段でも増えると2枚になる）。 */
export const fillPage = (c: CopyDesk, id = 'doc-1') => {
  const d = c.find(id)
  const pages = (rows: number) => {
    d.cells = { ...d.cells, goal: { ...d.cells.goal, text: Array.from({ length: rows }, (_, i) => `目標の${i + 1}行目`).join('\n') } }
    c.fact(d).versions.at(-1)!.cells = d.cells
    return c.copyPaper(d, c.latest(d), null).pageCount
  }
  let rows = 1
  while (pages(rows + 1) === 1) rows += 1
  pages(rows)
}

// ---- 窓 ----

export const COPY = '写しを印刷する'
export const oldCopy = (version: number) => `第${version}版の写しを印刷する`
export const CHANGED = '刷る内容が変わりました。もう一度確かめてください。'
/** 窓で見せていない印が紙に載ったので、紙を出さなかった知らせ（追補の5）。 */
export const MARKED = '刷る間に、紙に出る印が変わったため、紙は出していません。印刷の記録は残っています。'
export const RECHECK = 'もう一度確かめて、写しが要るなら印刷してください。'
export const OTHER_PAPER = '印刷用に届いた内容が、この窓の患者・文書・版と合わなかったため、紙は出ていません。印刷の記録は残っていることがあります。［閉じる］を押し、患者・文書・版を確かめてから、もう一度写しを印刷してください。また同じ知らせが出たら、印刷をやめて管理者に知らせてください。'
export const UNREAD = 'この版を読み込めませんでした。'
export const UNKNOWN = '印刷の記録ができたか分かりません。紙は出ていません。'
/** 「できていない」と言い切る文。 */
export const DENIED = /印刷(の記録)?(は|を|も)(していません|できていません)|記録(して|されて|できて)いません|(写し|印刷)の記録はありません/
export const copyWin = () => win(/写しを印刷する/)
export const copyText = () => textOf(copyWin())
/** 窓に出ている紙（刷る内容）の、ページごとの文字（C2）。 */
export const sheets = () => [...(copyWin()?.querySelectorAll('[data-record-sheet]') ?? [])].map((e) => squeeze(e.textContent))
export const paperSeen = () => sheets().join('')
/** 窓の、紙の中身を除いた文字（印の一覧・知らせ・理由が、紙に頼らず出ているかを見る）。 */
export const outsidePaper = () => {
  const copy = copyWin()?.cloneNode(true) as HTMLElement | undefined
  copy?.querySelectorAll('[data-record-sheet]').forEach((e) => e.remove())
  return squeeze(copy?.textContent)
}
export const openCopy = () => openWin(COPY, copyWin)
export const runCopy = () => inWin(copyWin(), COPY)
export const again = () => inWin(copyWin(), 'もう一度試す')
export const pick = (label: string) => choose(copyWin(), label)
/** 窓で選んである目的の言葉。 */
export const purposes = () => chosen(copyWin()).map((r) => squeeze(r.closest('label')?.textContent ?? r.getAttribute('aria-label')))
/** マウスの続けての押し（click の detail は1。0 だとキーボードの押しになり、2度押しの守りが数えない）。 */
export const mouse = (b: HTMLElement | null) => { if (b !== null) fireEvent.click(b, { detail: 1 }) }
export const copyPost = (c: Call) => printPost(c) && c.body.printKind === 'copy'
/** 写しの窓が読む、版の中身の口（今の版でも、この口で読む）。文書の読みには当たらない。 */
export const versionRead = (c: Call) => c.method === 'GET' && /^\/api\/documents\/[^/]+\/versions\/[^/]+$/.test(c.path)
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
/** 右の面の「前の版」の行にある、その版の写しのボタン。 */
export const oldButton = (version: number) => within(detailPane()).queryByRole('button', { name: oldCopy(version) })
/** 古い版の写しの窓を、右の面の「前の版」から開く（追補の1）。 */
export async function openOldCopy(version: number): Promise<void> {
  await waitFor(() => expect(pressable(oldButton(version)), `右の面に［${oldCopy(version)}］がない`).toBe(true))
  fireEvent.click(oldButton(version)!)
  await waitFor(() => expect(copyWin(), '写しの窓が開かない').not.toBeNull())
  await pause()
}

// ---- 部品自身の試験 ----

afterEach(close)

describe('#550 写しの窓の受入テストの部品（偽のサーバー）', () => {
  const answered = async (r: Response) => {
    const text = await r.text()
    return { status: r.status, body: (text === '' ? {} : JSON.parse(text)) as Json }
  }
  const ask = async (c: CopyDesk, over: Json = {}) =>
    answered(await c.fetch('/api/documents/doc-1/prints', { method: 'POST', body: JSON.stringify({ patientId: 'p-1', encounterId: 'e-1', versionId: 'doc-1-v1', requestId: 'a', printKind: 'copy', purpose: 'referral', acknowledgedUnlinkedSourceIds: ['row-a-ldl', 'row-a-nov'], ...over }) }))
  const read = async (c: CopyDesk, tail: string) => answered(await c.fetch(`/api/documents/doc-1${tail}?patientId=p-1&encounterId=e-1`))
  const code = (r: { status: number; body: Json }) => [r.status, String(r.body.type).replace('urn:zero:problem:', '')]
  const lines = (paper: unknown) => (paper as Sheets).pages.flatMap((p) => p.lines).map((l) => `${l.label}|${l.text}`)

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
    expect(lines(first.body.paper)).toEqual([
      '記入日|2026年12月12日', '初回・継続|継続（2回目）', '主病|■糖尿病　□高血圧症', '達成の目標|目標の文〔doc-1〕', '行動の目標|', '重点を置く領域|□食事　□運動', `指導の内容|${LITERAL}`, '前回の目標の達成の状況|',
      '体重|58.4 kg（2026/12/12 測定）', '|※出所が訂正された', 'HbA1c|7.4 %（2026/11/20 採取）', '|※別の患者の値だった', 'BMI|', '理解の確かめ|□患者が内容を理解したことを医師が確かめた', '医師|架空 一郎',
      `医療機関|${wrap(FACILITY)[0]}`, `|${wrap(FACILITY)[1]}`, '検査結果の一覧|LDLコレステロール 142 mg/dL（2026/11/20 採取）', '|※別の患者の値だった', '|クレアチニン 0.83 mg/dL（2026/11/20 採取）',
    ])
    const head = async (requestId: string, over: Json = {}) => {
      const { pages } = (await ask(c, { requestId, ...over })).body.paper as Sheets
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

  it('病名の「※」は訂正とほかの更新で分かれ、写した元の変化は確かめ終えた知らせの分も載り、別の患者の値には「取り込めていない訂正」を付けない', () => {
    const c = new CopyDesk(doctor)
    c.put(withValues('doc-aug'), { title: '前の計画' })
    c.put(withValues('doc-1'))
    const d = c.find('doc-1')
    c.fact(d).versions[0]!.cells = d.cells = { ...d.cells, goal: { text: '写した目標', copiedFrom: 'doc-aug-v1' } }
    c.withDisease('doc-1')
    sourceOf(c, 'dis-1').state = 'superseded'
    Object.assign(sourceOf(c, 'a-nov'), { state: 'unlinked', blocked: 'rj-1' })
    c.corrected('doc-aug')
    c.fact(d).acknowledged.push('goal/copied_superseded/doc-aug-v2')
    const marks = () => c.copyPaper(d, 1, null).pages[0]!.lines.filter((l) => l.isState).map((l) => l.text)
    expect(marks()).toEqual(['※写した元が訂正された', '※別の患者の値だった', '※新しい版に変わった'])
    c.diseaseCorrected = true
    Object.assign(sourceOf(c, 'a-nov'), { state: 'superseded' })
    c.cancelledElsewhere('doc-aug')
    expect(marks()).toEqual(['※写した元が取消された', '※出所が訂正された', '※取り込めていない訂正あり', '※出所が訂正された'])
  })

  it('版の読みだけが documentId・patientId・copyPaper を返し、紙は写しの印刷と番号・出力日時のほか同じ。古い版には、その版の知らせを返す。文書の読みと一覧には入らない', async () => {
    const c = new CopyDesk(doctor)
    mixed(c)
    const { body } = await read(c, '/versions/doc-1-v1')
    expect([body.documentId, body.patientId, body.versionId]).toEqual(['doc-1', 'p-1', 'doc-1-v1'])
    const printed = (await ask(c)).body.paper as Sheets
    expect(body.copyPaper).toEqual({ ...printed, pages: printed.pages.map((p) => ({ ...p, referenceText: null, issuedText: null })) })
    for (const tail of ['', '/versions']) expect(JSON.stringify((await read(c, tail)).body)).not.toMatch(/copyPaper|写し　/)
    expect(JSON.stringify(c.list('p-1'))).not.toMatch(/copyPaper|写し　/)
    // 体重と HbA1c を外した第2版ができても、第1版の知らせは第1版のもの
    sourceOf(c, 'a-nov').blocked = 'rj-1'
    c.corrected('doc-1')
    c.fact(c.find('doc-1')).versions[1]!.cells = { goal: { text: '新しい目標' } }
    const notices = async (n: number) => ((await read(c, `/versions/doc-1-v${n}`)).body.notices as Json[]).map((x) => x.kind)
    expect([await notices(1), await notices(2)]).toEqual([['lab_blocked_correction'], []])
  })

  it('紙がちょうど1枚の文書は、「※」が1段増えると2枚になり、続きの欄の名前に「（続き）」が付く', () => {
    const c = new CopyDesk(doctor)
    c.put(withValues('doc-1'))
    fillPage(c)
    const d = c.find('doc-1')
    expect(c.copyPaper(d, 1, null).pageCount).toBe(1)
    sourceOf(c, 'w-today').state = 'superseded'
    const two = c.copyPaper(d, 1, null)
    expect([two.pageCount, two.pages[0]!.lines.length, two.pages[1]!.lines[0]!.label, two.pages[1]!.pageText]).toEqual([2, 40, '医療機関（続き）', '2枚中2枚目'])
  })

  it('医師に返す版の中身と一覧の行に、一覧の欄の値も印の材料（行の ID・状態）つきで入り、写しを刷った記録は医師にだけ返る', () => {
    const c = new CopyDesk(doctor)
    mixed(c)
    c.copiedBefore('doc-1', 1, 'referral', NOW, '架空 三郎')
    const { version } = c.document(c.find('doc-1')) as { version: { fields: Json[] } }
    expect((version.fields.find((f) => f.fieldKey === 'labs')!.sources as Json[]).map((s) => [s.sourceRowId, s.sourceState])).toEqual([['row-a-ldl', 'unlinked'], ['row-a-cre', 'current']])
    const row = (c.list('p-1').documents as { versions: { sources: Json[]; copies: Json[] }[] }[])[0]!.versions[0]!
    expect(row.sources.map((s) => [s.fieldKey, s.sourceState])).toEqual([['weight', 'superseded'], ['hba1c', 'unlinked'], ['labs', 'unlinked'], ['labs', 'current']])
    expect(row.copies).toEqual([{ printNumber: 1, purpose: 'referral', printedAt: NOW, printedByName: '架空 三郎' }])
    const seen = Object.assign(new CopyDesk(nurse), { docs: c.docs, copies: c.copies })
    expect(JSON.stringify(seen.list('p-1'))).not.toMatch(/copies|referral/)
    expect(button(COPY)).toBeNull()
  })
})
