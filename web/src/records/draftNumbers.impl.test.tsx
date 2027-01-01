// 別の画面で下書きが替わったときの、画面の細かい分かれ（#1183、HZ-104）。受入テスト draftNumbers.acceptance.test.tsx が見ていない場面を確かめる：
// 残した入力の中身・消すまでの確かめ・画面を離れる前の知らせ・知らせまで面を送ることとフォーカスの行き先／読み直しも失敗したとき／確定の結果が分からない後の送り直しの番号／
// 別の画面の訂正の下書きが見つかったとき／破棄の後に前の食い違いの文が残らないこと／追記の、確定できたか分からない後の読み直し。
// #1138：確定が断られた後に欄がまた書けること、待つ間のボタン、断られた理由の知らせとフォーカス、［訂正する］が断られた後の遅い読み直し。架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { addendum, button as buttonIn, correcting, dialog as addendumDialog, draftCard, must, newDraft, openHistory, original, press as pressAddendum } from './addendumTestkit.test'
import { choices, resumeName, sides } from './draftMergeKit.test'
import { ExamScreen, type ExamFlushResult } from './ExamScreen'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

type Json = Record<string, unknown>
const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const at = '2026-12-12T01:03:00Z'
const acceptedAt = '2026-12-12T00:55:00Z'
const patient = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male' } as unknown as PatientDetail
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (type: string, extra: Json = {}, status = 409) => json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
const soap = { subjective: '', objective: '', assessment: '', plan: '' }
const draftRow = (over: Json = {}) => ({
  recordId: 'r-1', versionNumber: 1, attemptNumber: 1, revision: 2, clinicalAt: acceptedAt, clinicalAtOutsideServiceDate: false, lastDraftedAt: at, ...soap, subjective: '前に保存した訴え',
  baseVersionId: null, correctionReason: null, rewriteOf: null, quotations: [], ...over,
})
const finalizedRow = (n: number) => ({
  recordId: 'r-1', versionId: `v-${n}`, versionNumber: n, author: doctor, finalizedAt: at, finalizedBy: doctor, clinicalAt: acceptedAt, lastDraftedAt: at, ...soap, subjective: `第${n}版の文`, voiding: null, rewriteOf: null, addenda: [], quotations: [],
})
const correctionRow = (over: Json = {}) => draftRow({ versionNumber: 2, subjective: '訂正の書きかけ', baseVersionId: 'v-1', correctionReason: '前に保存した理由', ...over })

const pulse = { sourceKind: 'preinterview_measurement', sourceId: 'm-pulse', preinterviewId: 'pi-1', versionId: 'pv-1', versionNumber: 1, encounterId: 'e-1', sameEncounter: true, standardKind: 'pulse_rate', itemName: '脈拍', value: '72', unit: '/min', measuredAt: at, recordedBy: doctor, quoted: false }

/** 答えを場面ごとに差し替える偽のサーバー。 */
class Fake {
  drafts: Json[]
  finalized: Json[]
  readonly calls: { method: string; url: string; body: Json }[] = []
  save: (body: Json) => Response | Promise<Response> = () => problem('draft-already-finalized')
  finalize: (body: Json) => Response | Promise<Response> = () => problem('draft-already-finalized')
  create: () => Response | Promise<Response> = () => json({ recordId: 'r-9', revision: 1 }, 201)
  /** ［訂正する］の答え。 */
  correct: () => Response = () => problem('open-draft-exists', { recordId: 'r-1' })
  discard: () => Response | Promise<Response> = () => json({ recordId: 'r-1', versionNumber: 1, discardedAt: at })
  listFails = false
  /** 予診に、O欄に引用できる脈拍を1つ置く。 */
  withPulse = false
  /** 置いてあれば、受付の記録の読み直しはこれを待ってから、読んだ時点の一覧を答える（遅れて届く読み直し）。 */
  listWaits: Promise<void> | null = null

  constructor(drafts: Json[], finalized: Json[] = []) {
    this.drafts = drafts
    this.finalized = finalized
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => this.answer(String(input), init?.method ?? 'GET', typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {})))
  }

  bodies(url: RegExp): Json[] {
    return this.calls.filter((c) => url.test(c.url) && c.method !== 'GET').map((c) => c.body)
  }

  private async answer(url: string, method: string, body: Json): Promise<Response> {
    this.calls.push({ method, url, body })
    if (url === '/api/encounters/e-1') return json({ encounterId: 'e-1', patientId: 'p-1', serviceDate: '2026-12-12', acceptedAt, department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'return', status: 'in_examination' })
    if (url === '/api/encounters/e-1/records' && method === 'GET') {
      const list = this.listFails ? problem('internal-error', {}, 500) : json({ encounterId: 'e-1', patientId: 'p-1', finalizedVersions: this.finalized, myDrafts: this.drafts, otherDrafts: [] })
      await this.listWaits
      return list
    }
    if (url === '/api/encounters/e-1/records') return this.create()
    if (this.withPulse && url.startsWith('/api/encounters/e-1/preinterviews'))
      return json({ patientId: 'p-1', encounterId: 'e-1', preinterviews: [{ preinterviewId: 'pi-1', versionId: 'pv-1', versionNumber: 1, measuredAt: at, recordedAt: at, recordedBy: doctor, profession: 'nurse', interview: null, withheld: false, voiding: null, measurements: [{ ...pulse, measurementId: 'm-pulse', itemId: 'i-pulse' }] }] })
    if (this.withPulse && url.startsWith('/api/records/r-1/quotation-candidates')) return json({ patientId: 'p-1', preinterviewMeasurements: [pulse], labValues: [], preinterviewTruncated: false, labTruncated: false })
    if (/^\/api\/records\/[^/]+\/draft$/.test(url)) return this.save(body)
    if (/^\/api\/records\/[^/]+\/finalize$/.test(url)) return this.finalize(body)
    if (/^\/api\/records\/[^/]+\/discard$/.test(url)) return this.discard()
    if (/^\/api\/records\/[^/]+\/corrections$/.test(url)) return this.correct()
    if (url.startsWith('/api/records/rewrite-sources'))
      return json({ encounterId: 'e-1', patientId: 'p-1', items: [{ recordId: 'r-5', patient: { patientNumber: '99', name: '架空　次郎', nameKana: 'カクウ　ジロウ', birthDate: '1970-01-01' }, clinicalAt: acceptedAt, voidedAt: at, reason: '架空の取り違え' }] })
    return new Response('', { status: 404 })
  }
}

const settle = (ms = 40) => act(async () => new Promise<void>((resolve) => setTimeout(resolve, ms)))
const S = () => screen.getByRole<HTMLTextAreaElement>('textbox', { name: /^S（患者の訴え）/ })
const reason = () => screen.getByRole<HTMLTextAreaElement>('textbox', { name: /^訂正の理由/ })
const kept = () => screen.queryByRole('group', { name: '保存できなかった入力' })
const change = (el: HTMLElement, value: string) => fireEvent.change(el, { target: { value } })
const press = async (name: string) => {
  fireEvent.click(await screen.findByRole('button', { name }))
  await settle()
}
type View = { dirty: () => boolean | undefined; flush: () => Promise<ExamFlushResult> }
async function open(ready = '下書きを保存する'): Promise<View> {
  const dirty: boolean[] = []
  let flush: (() => Promise<ExamFlushResult>) | null = null
  render(<ExamScreen encounterId="e-1" patient={patient} onBack={() => undefined} onDirtyChange={(d) => dirty.push(d)} registerFlush={(f) => (flush = f ?? flush)} />)
  await screen.findByRole('button', { name: ready })
  await settle()
  return { dirty: () => dirty.at(-1), flush: () => act(async () => must(flush, '離れる前の保存')()) }
}

describe('REQ-321・HZ-104：保存できなかった入力を画面に残す（#1183）', () => {
  it('訂正の下書きが別の画面で破棄されていた：変えた欄と訂正の理由を残し、欄は次の下書きになり、消すまで画面を離れる前に知らせる', async () => {
    const server = new Fake([correctionRow()], [finalizedRow(1)])
    const view = await open()
    server.save = () => problem('draft-discarded')
    server.drafts = [correctionRow({ attemptNumber: 2, subjective: '別の画面の書きかけ' })]
    S().focus()
    change(S(), 'この画面で直した訴え')
    change(reason(), 'この画面で書いた理由')
    await press('下書きを保存する')
    const box = must(kept(), '残した入力')
    expect(box.textContent, '同じ第2版の新しい下書きと見分ける').toContain('破棄された訂正の下書き（第2版）に書いたもの')
    expect(box.textContent).toContain('S（患者の訴え）：この画面で直した訴え')
    expect(box.textContent).toContain('訂正の理由：この画面で書いた理由')
    expect(box.textContent).not.toContain('O（') // 変えていない欄は出さない
    expect(S().value).toBe('別の画面の書きかけ')
    expect(screen.getByText(/別の画面で破棄した可能性があります）。今は別の訂正の下書き（第2版）を開いています。/)).toBeTruthy()

    // 保存するものはもうないが、残した入力がある間は「離れると失われる」を知らせる
    expect(view.dirty()).toBe(true)
    expect(await view.flush()).toEqual(['kept-input'])

    // 消すのは、確かめてから
    await press('保存できなかった入力を消す')
    fireEvent.click(within(await screen.findByRole('dialog', { name: '保存できなかった入力を消す' })).getByRole('button', { name: 'やめる' }))
    expect(kept()).not.toBeNull()
    await press('保存できなかった入力を消す')
    await press('入力を消す')
    expect(kept()).toBeNull()
    expect(view.dirty()).toBe(false)
    expect(await view.flush()).toEqual([])
  })

  it('書いていた S の欄が次の下書きに替わったら、続けて打った文がそこへ入らないよう、残した入力へフォーカスを移す。ほかの所にいれば動かさない', async () => {
    const server = new Fake([draftRow()])
    await open()
    server.save = () => problem('draft-already-finalized')
    server.finalized = [finalizedRow(1)]
    server.drafts = [correctionRow()]
    S().focus()
    change(S(), '書いている途中の文')
    fireEvent.click(screen.getByRole('button', { name: '下書きを保存する' }))
    await waitFor(() => expect(kept()).not.toBeNull())
    await waitFor(() => expect(document.activeElement).toBe(kept()))

    const back = screen.getByRole('button', { name: '受付一覧に戻る' })
    server.save = () => problem('draft-discarded')
    server.drafts = [correctionRow({ attemptNumber: 2 })]
    change(S(), 'もう1つの書きかけ')
    back.focus()
    fireEvent.click(screen.getByRole('button', { name: '下書きを保存する' }))
    await waitFor(() => expect(must(kept(), '残した入力').textContent).toContain('もう1つの書きかけ'))
    expect(must(kept(), '残した入力').textContent, '前に残した入力も消えない').toContain('書いている途中の文')
    expect(document.activeElement).toBe(back)
  })

  /** 面を送った先（jsdom は位置を持たないので、呼ばれた要素の文で見る。実際の見え方は web/e2e/record-draft-numbers.e2e.ts）。 */
  const watchReveal = () => {
    const shown: string[] = []
    Element.prototype.scrollIntoView = function (this: Element) {
      shown.push(this.textContent)
    }
    return shown
  }
  afterEach(() => {
    Reflect.deleteProperty(Element.prototype, 'scrollIntoView')
  })

  it.each(['下書きを保存する', '内容を確かめて訂正を確定する'])('下の帯の［%s］を押して断られた：記録の面を理由の知らせまで送り、フォーカスを残した入力へ移す（body に落とさない）', async (name) => {
    const server = new Fake([correctionRow()], [finalizedRow(1)])
    await open()
    server.save = () => problem('draft-already-finalized')
    server.finalized = [finalizedRow(1), finalizedRow(2)]
    server.drafts = [correctionRow({ versionNumber: 3, correctionReason: '別の画面の理由' })]
    change(reason(), 'この画面で書き足した理由')
    const shown = watchReveal()
    const pressed = screen.getByRole('button', { name })
    pressed.focus()
    fireEvent.click(pressed)
    await waitFor(() => expect(document.activeElement).toBe(must(kept(), '残した入力')))
    await settle()
    expect(document.activeElement).toBe(kept())
    expect(shown).toEqual([expect.stringMatching(/別の画面で確定した可能性があります）。今は訂正の下書き（第3版）を開いています。/)])
    expect(screen.queryByRole('dialog')).toBeNull()
  })

  it('ほかの所にフォーカスがあるときも、面は理由の知らせまで送る。残す入力がないとき（確定の窓で断られた）も同じ', async () => {
    const server = new Fake([draftRow()])
    await open()
    server.finalized = [finalizedRow(1)]
    server.drafts = [correctionRow()]
    await press('内容を確かめて確定する')
    const shown = watchReveal()
    await press('確定する')
    expect(kept()).toBeNull()
    expect(shown).toEqual([expect.stringMatching(/別の画面で確定した可能性があります）。今は訂正の下書き（第2版）を開いています。/)])

    server.save = () => problem('draft-discarded')
    server.drafts = [correctionRow({ attemptNumber: 2 })]
    change(S(), 'この画面の書きかけ')
    const back = screen.getByRole('button', { name: '受付一覧に戻る' })
    back.focus()
    await press('下書きを保存する')
    expect(document.activeElement).toBe(back)
    expect(shown[1]).toMatch(/別の画面で破棄した可能性があります/)
  })

  it('［内容を確かめて確定する］を続けて2回押し、1回目の保存が断られた：2回目が、見ていない訂正の下書きの確定の窓を開かない', async () => {
    const server = new Fake([draftRow()])
    await open()
    server.save = () => problem('draft-already-finalized')
    server.finalized = [finalizedRow(1)]
    server.drafts = [correctionRow()]
    change(S(), '書いている途中の文')
    const finalize = screen.getByRole('button', { name: '内容を確かめて確定する' })
    fireEvent.click(finalize)
    fireEvent.click(finalize)
    await waitFor(() => expect(kept()).not.toBeNull())
    await settle()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(screen.getByText(/別の画面で確定した可能性があります）。今は訂正の下書き（第2版）/)).toBeTruthy()
  })

  it.each(['1回目の応答が返る前', '1回目の応答が返った後', '1回だけ押し、押している間に欄の自動の保存の応答が返った'])('確定のボタンの2度押し（%s）：替わった下書きの確定の窓を開かず、理由の知らせも消さない。読んでから押し直すと窓が開き、残した入力が入っていないことを書く', async (when) => {
    const server = new Fake([correctionRow()], [finalizedRow(1)])
    await open()
    server.save = () => problem('draft-already-finalized')
    server.finalized = [finalizedRow(1), finalizedRow(2)]
    server.drafts = [correctionRow({ versionNumber: 3, correctionReason: '別の画面の理由' })]
    change(S(), 'この画面で書き足した訴え')
    const finalize = screen.getByRole('button', { name: '内容を確かめて訂正を確定する' })
    fireEvent.pointerDown(finalize)
    if (when.startsWith('1回だけ')) {
      fireEvent.blur(S())
      await waitFor(() => expect(kept()).not.toBeNull())
      finalize.focus()
      fireEvent.click(finalize, { detail: 1 })
    } else {
      fireEvent.click(finalize, { detail: 1 })
      if (when.endsWith('返った後')) await waitFor(() => expect(kept()).not.toBeNull())
      else expect(kept()).toBeNull()
      fireEvent.pointerDown(finalize)
      finalize.focus() // ブラウザは押したボタンにフォーカスを移す
      fireEvent.click(finalize, { detail: 2 })
    }
    await waitFor(() => expect(kept()).not.toBeNull())
    await settle()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(screen.getByText(/別の画面で確定した可能性があります）。今は訂正の下書き（第3版）を開いています。/)).toBeTruthy()
    expect(document.activeElement).toBe(kept())

    fireEvent.pointerDown(finalize)
    fireEvent.click(finalize, { detail: 1 })
    const dialog = await screen.findByRole('dialog', { name: '訂正を確定する' })
    expect(dialog.textContent).toContain('別の画面の理由')
    expect(dialog.textContent).toContain('保存できなかった入力（訂正の下書き（第2版）に書いたもの）が残っています。写した文のほかは、この内容に入っていません。')
  })

  it('残した入力がなければ、確定の窓に注意を出さない。キーボードで押しても窓は開く', async () => {
    new Fake([draftRow()])
    await open()
    fireEvent.click(screen.getByRole('button', { name: '内容を確かめて確定する' }), { detail: 0 })
    expect((await screen.findByRole('dialog', { name: '記録を確定する' })).textContent).not.toContain('保存できなかった入力')
  })

  it('消す窓に、どの下書きのどの項目の何を消すかを全部出す。消した後のフォーカスは、残りがあれば残した入力、なければ S の欄（body に落とさない）', async () => {
    const server = new Fake([draftRow()])
    await open()
    server.save = () => problem('draft-already-finalized')
    server.finalized = [finalizedRow(1)]
    server.drafts = [correctionRow()]
    change(S(), '残したい訴え')
    change(screen.getByRole('textbox', { name: /^P（計画）/ }), '残したい計画')
    await press('下書きを保存する')
    server.save = () => problem('draft-discarded')
    server.drafts = [correctionRow({ attemptNumber: 2 })]
    change(reason(), '残したい理由')
    await press('下書きを保存する')

    const removeButtons = () => within(must(kept(), '残した入力')).getAllByRole('button', { name: '保存できなかった入力を消す' })
    const openRemove = async (i: number) => {
      removeButtons()[i].focus()
      fireEvent.click(removeButtons()[i])
      return screen.findByRole('dialog', { name: '保存できなかった入力を消す' })
    }
    // 新しく残したものが上（すぐ上の理由の文は、新しいほうの話）
    const second = await openRemove(0)
    expect(second.textContent).toContain('破棄された訂正の下書き（第2版）に書いた 訂正の理由 の入力を消します。')
    expect(second.textContent).toContain('訂正の理由：残したい理由')
    expect(second.textContent).not.toContain('残したい訴え')
    await press('入力を消す')
    expect(removeButtons()).toHaveLength(1)
    expect(document.activeElement).toBe(kept())

    const first = await openRemove(0)
    expect(first.textContent).toContain('下書きに書いた S（患者の訴え）・P（計画） の入力を消します。')
    expect(first.textContent).toContain('消した入力は戻せません。')
    expect(within(first).getByRole('region', { name: '消す入力の内容' }).textContent).toBe('S（患者の訴え）：残したい訴えP（計画）：残したい計画')
    await press('入力を消す')
    expect(kept()).toBeNull()
    expect(document.activeElement).toBe(S())
  })

  it('記録の欄が出ていないときに最後の1件を消したら、確定した記録の見出しへフォーカスを移す', async () => {
    const server = new Fake([draftRow()])
    await open()
    server.save = () => problem('draft-already-finalized')
    server.finalized = [finalizedRow(1)]
    server.drafts = []
    change(S(), 'この画面だけにある文')
    await press('下書きを保存する')
    expect(screen.queryByRole('textbox', { name: /^S（患者の訴え）/ })).toBeNull()
    screen.getByRole('button', { name: '保存できなかった入力を消す' }).focus()
    await press('保存できなかった入力を消す')
    await press('入力を消す')
    expect(document.activeElement).toBe(screen.getByRole('heading', { name: 'この受付の確定した記録' }))
  })

  it('読み直しも失敗して診察画面を開けないときも、書いた文は画面で読める', async () => {
    const server = new Fake([draftRow()])
    await open()
    server.save = () => problem('draft-already-finalized')
    server.listFails = true
    change(S(), 'どこにも残っていない文')
    await press('下書きを保存する')
    await screen.findByText(/この受付の診察画面を開けませんでした/)
    expect(must(kept(), '残した入力').textContent).toContain('どこにも残っていない文')
    expect(screen.getByText(/別の画面で確定した可能性があります/)).toBeTruthy()
    screen.getByRole('button', { name: '保存できなかった入力を消す' }).focus()
    await press('保存できなかった入力を消す')
    await press('入力を消す')
    expect(document.activeElement).toBe(screen.getByRole('heading', { name: '診察' }))
  })

  it.each(['draft-not-found', 'draft-revision-conflict'])('409 %s で、読み直すとその下書きがもうない：入力を残し、上書きを選ばせない', async (type) => {
    const server = new Fake([draftRow()])
    await open()
    server.save = () => problem(type, { lastDraftedAt: at, currentRevision: 3 })
    server.drafts = []
    change(S(), 'この画面だけにある文')
    await press('下書きを保存する')
    expect(must(kept(), '残した入力').textContent).toContain('この画面だけにある文')
    expect(choices()).toEqual([])
    expect(screen.getByText(type === 'draft-not-found' ? /この下書きは見つかりません（別の画面で片付けた可能性があります）。/ : /別の画面で破棄した可能性があります/)).toBeTruthy()
    expect(S().value).toBe('')
  })

  it('新しい記録の最初の保存で、別の画面の訂正の下書きが見つかった（409 open-draft-exists）：訂正の下書きを上書きさせず、書いた文を残す', async () => {
    const server = new Fake([])
    await open()
    server.create = () => problem('open-draft-exists', { recordId: 'r-1' })
    server.finalized = [finalizedRow(1)]
    server.drafts = [correctionRow()]
    change(S(), '新しい記録に書いた文')
    await press('下書きを保存する')
    await screen.findByText(/別の画面で始めた訂正の下書きがあります。/)
    expect(choices()).toEqual([])
    expect(must(kept(), '残した入力').textContent).toContain('新しい記録に書いた文')
    expect(server.bodies(/\/draft$/)).toEqual([])
  })
})

describe('REQ-320・HZ-104：名指しの番号と知らせ（#1183）', () => {
  it('確定の結果が分からない後の［確定されたか確かめる］は、窓を開いたときと同じ requestId・版・試み・revision で送る', async () => {
    const server = new Fake([correctionRow({ attemptNumber: 3, revision: 5 })], [finalizedRow(1)])
    await open()
    server.finalize = () => Promise.reject(new TypeError('network'))
    await press('内容を確かめて訂正を確定する')
    await press('訂正を確定する')
    server.drafts = [correctionRow({ versionNumber: 3, attemptNumber: 1, revision: 5 })] // 別の画面で先に進んでいても、窓の対象は変わらない
    await press('やめる')
    await press('確定されたか確かめる')
    await press('確定されたか確かめる')
    const sent = server.bodies(/\/finalize$/)
    expect(sent).toHaveLength(2)
    expect(sent[0]).toMatchObject({ versionNumber: 2, attemptNumber: 3, expectedRevision: 5 })
    expect(sent[1]).toEqual(sent[0])
  })

  it('確定の窓を開いた後に、前の操作の読み直しが遅れて届いて下書きが替わっても、確定で送る記録・版・試み・revision は窓を開いたときのもの', async () => {
    const server = new Fake([], [finalizedRow(1)])
    await open('訂正する')
    // 別の画面で訂正が始まっていて、この画面の［訂正する］は断られた。その読み直しが返る前に、新しい記録を書いて確定の窓を開く
    let arrive: () => void = () => undefined
    server.listWaits = new Promise<void>((resolve) => (arrive = resolve))
    server.drafts = [correctionRow({ attemptNumber: 3, revision: 7 })]
    await press('訂正する')
    await press('この受付に新しい記録を書く')
    server.save = () => json({ recordId: 'r-9', revision: 2, lastDraftedAt: at, clinicalAtOutsideServiceDate: false, quotations: [] })
    change(S(), '新しい記録の文')
    await press('内容を確かめて確定する')
    const dialog = await screen.findByRole('dialog', { name: '記録を確定する' })
    await act(async () => arrive())
    await settle()
    expect(S().value, '読み直しで下書きが替わっている（この試験の前提）').toBe('訂正の書きかけ')
    expect(dialog.textContent).toContain('新しい記録の文')
    fireEvent.click(within(dialog).getByRole('button', { name: '確定する' }))
    await settle()
    expect(server.calls.filter((c) => c.url.endsWith('/finalize')).map((c) => c.url)).toEqual(['/api/records/r-9/finalize'])
    expect(server.bodies(/\/finalize$/)[0]).toMatchObject({ versionNumber: 1, attemptNumber: 1, expectedRevision: 2 })
  })

  it('#1598：保存を待つ間に破棄の窓を開き、その保存が別の画面の保存と重なった：窓の［破棄する］を押しても破棄を送らず、両方の文を残して選ばせる。選んでから破棄すると、「破棄しました」の後に「まだ保存されていません」を残さない', async () => {
    const server = new Fake([draftRow()])
    await open()
    let answer: (r: Response) => void = () => undefined
    server.save = () => new Promise<Response>((resolve) => (answer = resolve))
    change(S(), 'この画面の文')
    fireEvent.click(screen.getByRole('button', { name: '下書きを保存する' }))
    fireEvent.click(screen.getByRole('button', { name: '下書きを破棄する' }))
    const dialog = await screen.findByRole('dialog', { name: '下書きを破棄する' })
    server.drafts = [draftRow({ revision: 3, subjective: '別の画面で保存した文' })]
    answer(problem('draft-revision-conflict', { lastDraftedAt: at, currentRevision: 3 }))
    change(within(dialog).getByLabelText(/破棄の理由/), '架空の理由')
    fireEvent.click(within(dialog).getByRole('button', { name: '破棄する' }))
    await screen.findByText(/何も破棄していません/)
    await settle()
    expect(server.calls.filter((c) => c.url.includes('/discard'))).toEqual([])
    expect(screen.queryByText(/下書きを破棄しました/)).toBeNull()
    expect(choices()).toEqual(['S（患者の訴え）'])
    expect(sides('S（患者の訴え）').other).toBeTruthy()

    server.save = () => json({ revision: 4, lastDraftedAt: at })
    fireEvent.click(sides('S（患者の訴え）').mine)
    await press(resumeName)
    fireEvent.click(screen.getByRole('button', { name: '下書きを破棄する' }))
    const again = await screen.findByRole('dialog', { name: '下書きを破棄する' })
    server.drafts = []
    change(within(again).getByLabelText(/破棄の理由/), '架空の理由')
    fireEvent.click(within(again).getByRole('button', { name: '破棄する' }))
    await screen.findByText(/下書きを破棄しました/)
    await settle()
    expect(screen.queryByText(/まだ保存されていません/)).toBeNull()
  })
})

describe('REQ-320：確定へ進む間は書けず、進めなければまた書ける（#1138。受入テスト examSaveConfirm.acceptance.test.tsx が見ていない分かれ）', () => {
  const boxes = () => [...document.querySelectorAll<HTMLTextAreaElement>('[data-record-editor] textarea')]
  const alerts = () => screen.queryAllByRole('alert').map((e) => e.textContent).join(' ')

  it.each([
    ['診療の日時が受付の日と違う', () => problem('clinical-at-outside-service-date', {}, 400), /診療の日時が受付の日と違うため、確定できませんでした/],
    ['検査の指示の下書きが残っている', () => problem('open-order-drafts', { kinds: ['lab_order'] }), /検査の指示の下書きがあります/],
    ['処方の下書きが残っている', () => problem('open-prescription-drafts', { count: 1, kinds: ['prescription'] }), /処方の下書きが 1 件あります/],
    ['403（権限がない）', () => problem('forbidden', {}, 403), /記録は確定していません。この操作をする権限がありません。/],
  ] as const)('確定そのものが断られた（%s）：送信中は書けず、断られたら理由が出て、4欄と訂正の理由をまた書ける。フォーカスは確定のボタンに戻り、直した文が次に保存される', async (_, answer, text) => {
    const server = new Fake([correctionRow()], [finalizedRow(1)])
    await open()
    let reply: () => void = () => undefined
    server.finalize = () => new Promise<Response>((resolve) => (reply = () => resolve(answer())))
    await press('内容を確かめて訂正を確定する')
    await press('訂正を確定する')
    expect(boxes()).toHaveLength(5)
    expect(boxes().filter((b) => !b.readOnly)).toEqual([])
    await act(async () => reply())
    await settle()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(alerts()).toMatch(text)
    expect(boxes()).toHaveLength(5)
    expect(boxes().filter((b) => b.readOnly)).toEqual([])
    expect(document.activeElement).toBe(screen.getByRole('button', { name: '内容を確かめて訂正を確定する' }))

    server.save = () => json({ revision: 3, lastDraftedAt: at, clinicalAtOutsideServiceDate: false, quotations: [] })
    change(S(), '断られた後に直した訴え')
    change(reason(), '断られた後に直した理由')
    await press('下書きを保存する')
    expect(server.bodies(/\/draft$/).at(-1)).toMatchObject({ subjective: '断られた後に直した訴え', correctionReason: '断られた後に直した理由' })
  })

  // 500 は「断られた」ではない（サーバーで確定し終わっていることがある）。欄は書けるようにせず、確かめ直してもらう（#1521）
  it('確定が 500 で終わった：断られたとは扱わない。窓は残り、［やめる］で閉じても5欄は書けないまま、知らせと［確定されたか確かめる］が残って、フォーカスはそのボタンにある', async () => {
    const server = new Fake([correctionRow()], [finalizedRow(1)])
    await open()
    server.finalize = () => problem('internal-error', {}, 500)
    await press('内容を確かめて訂正を確定する')
    await press('訂正を確定する')
    await settle()
    expect(screen.getByRole('dialog', { name: '訂正を確定する' })).toBeTruthy()
    expect(document.body.textContent).not.toContain('確定できませんでした')
    await press('やめる')
    await settle()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(document.body.textContent).toContain('確定できたかどうか分かっていません。［確定されたか確かめる］を押してください。')
    expect(document.body.textContent).not.toContain('確定できませんでした')
    expect(boxes()).toHaveLength(5)
    expect(boxes().filter((b) => !b.readOnly)).toEqual([])
    expect(document.activeElement).toBe(screen.getByRole('button', { name: '確定されたか確かめる' }))
  })

  it('確定へ進む保存を待つ間、確定のボタンは押せない形（aria-disabled）でもフォーカスを失わず、［下書きを破棄する］［下書きを保存する］は押せない', async () => {
    const server = new Fake([draftRow()])
    await open()
    let answer: (r: Response) => void = () => undefined
    server.save = () => new Promise<Response>((resolve) => (answer = resolve))
    change(S(), '書き足した文')
    const finalize = screen.getByRole<HTMLButtonElement>('button', { name: '内容を確かめて確定する' })
    finalize.focus()
    await press('内容を確かめて確定する')
    expect([finalize.disabled, finalize.getAttribute('aria-disabled')]).toEqual([false, 'true'])
    expect(document.activeElement).toBe(finalize)
    for (const name of ['下書きを破棄する', '下書きを保存する']) expect(screen.getByRole<HTMLButtonElement>('button', { name }).disabled, name).toBe(true)
    await act(async () => answer(json({ revision: 3, lastDraftedAt: at, clinicalAtOutsideServiceDate: false, quotations: [] })))
    await screen.findByRole('dialog', { name: '記録を確定する' })
  })

  it('確定へ進む保存を待つ間に、間を空けて確定のボタンをもう一度押し、保存が失敗した：2回目の分で保存し直して窓を開くことはせず、失敗の知らせを残す', async () => {
    const server = new Fake([draftRow()])
    await open()
    let answer: (r: Response) => void = () => undefined
    server.save = () => new Promise<Response>((resolve) => (answer = resolve))
    change(S(), '書き足した文')
    await press('内容を確かめて確定する')
    await press('内容を確かめて確定する')
    server.save = () => json({ revision: 3, lastDraftedAt: at, clinicalAtOutsideServiceDate: false, quotations: [] })
    await act(async () => answer(problem('internal-error', {}, 500)))
    await settle()
    expect(server.bodies(/\/draft$/)).toHaveLength(1)
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(alerts()).toMatch(/保存できたか確かめられませんでした。入力は残っています。/)
    expect([S().readOnly, S().value]).toEqual([false, '書き足した文'])
  })

  it('確定へ進む保存を待つ間は、［O欄に引用］を押しても受け付けない（ボタンは押せない形で残る）。窓を閉じると押せる', async () => {
    const server = new Fake([draftRow()])
    server.withPulse = true
    render(<ExamScreen encounterId="e-1" patient={patient} onBack={() => undefined} onDirtyChange={() => undefined} registerFlush={() => undefined} canReadPreinterview />)
    const quote = await screen.findByRole('button', { name: /^O欄に引用　脈拍/ })
    let answer: (r: Response) => void = () => undefined
    server.save = () => new Promise<Response>((resolve) => (answer = resolve))
    change(S(), '書き足した文')
    await press('内容を確かめて確定する')
    expect(quote.getAttribute('aria-disabled')).toBe('true')
    fireEvent.click(quote)
    await act(async () => answer(json({ revision: 3, lastDraftedAt: at, clinicalAtOutsideServiceDate: false, quotations: [] })))
    await screen.findByRole('dialog', { name: '記録を確定する' })
    await settle()
    expect(server.bodies(/\/draft$/)).toHaveLength(1)
    await press('やめる')
    expect(quote.getAttribute('aria-disabled')).toBeNull()
  })
})

describe('REQ-321・HZ-104・HZ-110：断られた理由の知らせと、待つ間に書いた文（#1208 のレビューの推奨。#1138）', () => {
  it('自動の保存が断られ、読み直しを待つ間に［内容を確かめて確定する］を押しても、次の下書きがなくても、理由の知らせは残る', async () => {
    const server = new Fake([draftRow()])
    await open()
    server.save = () => problem('draft-already-finalized')
    server.finalized = [finalizedRow(1)]
    server.drafts = []
    let arrive: () => void = () => undefined
    server.listWaits = new Promise<void>((resolve) => (arrive = resolve))
    change(S(), '書いている途中の文')
    fireEvent.blur(S())
    await screen.findByText(/別の画面で確定した可能性があります/)
    await press('内容を確かめて確定する')
    await act(async () => arrive())
    await settle()
    expect(must(kept(), '残した入力').textContent).toContain('書いている途中の文')
    expect(screen.getByText(/この記録は、既に確定されています（別の画面で確定した可能性があります）。/)).toBeTruthy()
    expect(screen.queryByRole('dialog')).toBeNull()
  })

  it('確定が「既に確定」で断られ、残す入力も次の下書きもない：フォーカスは理由の知らせへ移り（body に落とさない）、確定した内容を確かめるよう書く', async () => {
    const server = new Fake([draftRow()])
    await open()
    await press('内容を確かめて確定する')
    server.finalized = [finalizedRow(1)]
    server.drafts = []
    await press('確定する')
    const text = '既に確定されています（別の画面で確定した可能性があります）。確定した内容を下で確かめてください。'
    expect(screen.getByText(new RegExp(text))).toBeTruthy()
    expect(kept()).toBeNull()
    expect(screen.queryByRole('button', { name: '内容を確かめて確定する' })).toBeNull()
    expect(document.activeElement?.textContent).toContain(text)
    expect(document.activeElement).not.toBe(document.body)
  })

  it('破棄の応答がなく、確かめたら別の画面で確定されていた：読み直しを待つ間に書いた文も残す', async () => {
    const server = new Fake([draftRow()])
    await open()
    server.discard = () => Promise.reject(new TypeError('network'))
    server.finalized = [finalizedRow(1)]
    server.drafts = []
    // 1回目の読み（破棄できたかの確かめ）と2回目の読み（画面の読み直し）を別々に待たせる
    let first: () => void = () => undefined
    let second: () => void = () => undefined
    server.listWaits = new Promise<void>((resolve) => (first = resolve))
    await press('下書きを破棄する')
    change(screen.getByLabelText(/破棄の理由/), '架空の理由')
    await press('破棄する')
    server.listWaits = new Promise<void>((resolve) => (second = resolve))
    await act(async () => first())
    await settle()
    expect(kept()).toBeNull()
    change(S(), '読み直しを待つ間に書いた文')
    await act(async () => second())
    await settle()
    expect(must(kept(), '残した入力').textContent).toContain('読み直しを待つ間に書いた文')
    expect(screen.getByText(/この記録は、既に確定されています/)).toBeTruthy()
  })

  it('破棄の窓を開いている間に、下書きが見つからない（draft-not-found）と分かった：片付き方が分からないので「別のものに替わりました」と書く', async () => {
    const server = new Fake([draftRow()])
    await open()
    let answer: (r: Response) => void = () => undefined
    server.save = () => new Promise<Response>((resolve) => (answer = resolve))
    server.drafts = []
    change(S(), 'この画面の文')
    fireEvent.click(screen.getByRole('button', { name: '下書きを保存する' }))
    fireEvent.click(screen.getByRole('button', { name: '下書きを破棄する' }))
    await act(async () => answer(problem('draft-not-found')))
    await settle()
    change(screen.getByLabelText(/破棄の理由/), '架空の理由')
    await press('破棄する')
    expect(screen.getByText(/破棄しようとした下書きは、別のものに替わりました。今の操作では何も破棄していません。/)).toBeTruthy()
    expect(document.body.textContent).not.toContain('null')
    expect(server.bodies(/\/discard$/)).toEqual([])
  })

  /** ［訂正する］が断られ、その読み直しが遅い間に、新しい記録に書き始めたところまで進める。 */
  const writeWhileRereading = async (server: Fake) => {
    await open('訂正する')
    let arrive: () => void = () => undefined
    server.listWaits = new Promise<void>((resolve) => (arrive = resolve))
    server.drafts = [correctionRow()]
    await press('訂正する')
    await press('この受付に新しい記録を書く')
    change(S(), '新しい記録に書き始めた文')
    return () => act(async () => arrive())
  }

  it('［訂正する］が断られた後の読み直しが遅れて届いた：待つ間に新しい記録に書き始めた文を残してから、訂正の下書きに替える', async () => {
    const arrive = await writeWhileRereading(new Fake([], [finalizedRow(1)]))
    await arrive()
    await settle()
    expect(must(kept(), '残した入力').textContent).toContain('新しい記録に書き始めた文')
    expect(S().value).toBe('訂正の書きかけ')
    expect(screen.getByText(/訂正を始められませんでした/)).toBeTruthy()
  })

  it.each([
    ['途中だった', '断られた後'],
    ['先に終わった', '断られた後'],
    ['先に終わった', '断られる前'],
  ])('［訂正する］が「新しい版がある」で断られ、読み直しが遅い間に新しい記録を書いた。その保存が、読み直しが届いたときに%s（新しい記録の欄を開いたのは%s）：保存できた文が欄に残り、「保存できなかった」と書かない（#1201）', async (when, opened) => {
    const server = new Fake([], [finalizedRow(1)])
    server.correct = () => problem('version-not-latest')
    let answer: () => void = () => undefined
    const maySave = new Promise<void>((resolve) => (answer = resolve))
    server.save = async (body) => {
      await maySave
      server.drafts = [draftRow({ recordId: 'r-9', subjective: body.subjective })]
      return json({ revision: 2, lastDraftedAt: at, clinicalAtOutsideServiceDate: false, quotations: [] })
    }
    await open('訂正する')
    let arrive: () => void = () => undefined
    server.listWaits = new Promise<void>((resolve) => (arrive = resolve))
    server.finalized = [finalizedRow(2)]
    for (const name of opened === '断られた後' ? ['訂正する', 'この受付に新しい記録を書く'] : ['この受付に新しい記録を書く', '訂正する']) await press(name)
    change(S(), '新しい記録に書き始めた文')
    fireEvent.blur(S())
    await settle()
    for (const step of when === '途中だった' ? [arrive, answer] : [answer, arrive]) {
      await act(async () => step())
      await settle()
    }
    expect(server.bodies(/\/draft$/)).toHaveLength(1)
    expect(S().value).toBe('新しい記録に書き始めた文')
    expect(kept()).toBeNull()
    expect(screen.getByText(/新しい版があります/)).toBeTruthy()
    // 続けて書いた文も、同じ下書きの続きとして保存される（別の画面の保存と食い違ったことにならない）
    change(S(), '新しい記録に書き始めた文の続き')
    await press('下書きを保存する')
    expect(server.bodies(/\/draft$/).at(-1)).toMatchObject({ expectedRevision: 2, subjective: '新しい記録に書き始めた文の続き' })
  })

  it.each(['待つ間に書いた', '書かなかった'])('［取消した記録を写して書き直す］の応答を%s：書いた文は残した入力になり、フォーカスを写した下書きの S へ移さない。書かなければ S へ移す（#1201）', async (how) => {
    const server = new Fake([])
    let answer: () => void = () => undefined
    const mayCreate = new Promise<void>((resolve) => (answer = resolve))
    server.create = async () => {
      await mayCreate
      server.drafts = [draftRow({ recordId: 'r-9', revision: 1, subjective: '写した文', rewriteOf: { recordId: 'r-5', voidedAt: at } })]
      return json({ recordId: 'r-9', revision: 1 }, 201)
    }
    await open()
    await press('取消した記録を写して書き直す')
    await screen.findByText(/架空の取り違え/)
    await press('この記録を写す')
    act(() => S().focus())
    if (how === '待つ間に書いた') change(S(), '待つ間に書いた文')
    await act(async () => answer())
    await settle()
    expect(S().value).toBe('写した文')
    if (how === '待つ間に書いた') {
      expect(must(kept(), '残した入力').textContent).toContain('待つ間に書いた文')
      expect(document.activeElement).toBe(kept())
    } else {
      expect(kept()).toBeNull()
      expect(document.activeElement).toBe(S())
    }
  })
})

describe('REQ-320・HZ-187：別の下書きに替わったことの知らせと、破棄の窓（#1201。受入テスト discardSeenDraft.acceptance.test.tsx が見ていない分かれ）', () => {
  const discardDialog = async () => {
    await press('下書きを破棄する')
    return screen.findByRole('dialog', { name: '下書きを破棄する' })
  }
  const submit = async (dialog: HTMLElement) => {
    change(within(dialog).getByLabelText(/破棄の理由/), '架空の理由')
    fireEvent.click(within(dialog).getByRole('button', { name: '破棄する' }))
    await settle()
  }
  const four = { subjective: '頭が重いという架空の訴え', objective: '架空の所見', assessment: '架空の評価', plan: '架空薬 14単位' }

  it.each([
    ['4欄が全部同じ', {}],
    ['O だけが違う', { objective: '架空の所見。追加あり' }],
    ['A だけが違う', { assessment: '架空の評価。追加あり' }],
    ['P の末尾だけが違う', { plan: '架空薬 14単位。次回に採血' }],
  ])('作り直した訂正の下書きに替わった（%s。種類・版・時刻は同じ）：窓に、先に見ていた下書きとは別の下書きだと書く。保存しても、欄を続けて書いても消えない', async (_, over) => {
    const server = new Fake([correctionRow({ ...four })], [finalizedRow(1)])
    await open()
    server.save = () => problem('draft-discarded')
    server.drafts = [correctionRow({ ...four, attemptNumber: 2, ...over })]
    change(S(), '書き足した文')
    await press('下書きを保存する')
    const dialog = await discardDialog()
    expect(dialog.textContent).toMatch(/先に見ていた下書きとは別の下書きです（別の画面で書いたもの）/)
    fireEvent.click(within(dialog).getByRole('button', { name: 'やめる' }))

    server.save = () => json({ revision: 3, lastDraftedAt: at, clinicalAtOutsideServiceDate: false, quotations: [] })
    change(S(), 'この画面で続けて書いた文')
    await press('下書きを保存する')
    expect((await discardDialog()).textContent).toMatch(/とは別の下書きです/)
  })

  it('自分で［訂正する］を押して始めた訂正の下書きには書かない。断られて、別の画面の訂正の下書きが開いたときは書く', async () => {
    for (const mine of [true, false]) {
      const server = new Fake([], [finalizedRow(1)])
      if (mine) server.correct = () => json({ recordId: 'r-1', versionNumber: 2, attemptNumber: 1, revision: 1 }, 201)
      await open('訂正する')
      server.drafts = [correctionRow()]
      await press('訂正する')
      expect(S().value).toBe('訂正の書きかけ')
      const text = (await discardDialog()).textContent
      if (mine) expect(text).not.toMatch(/別の下書き|別の画面で/)
      else expect(text).toMatch(/とは別の下書きです/)
      cleanup()
    }
  })

  it('破棄した後に、同じ版で作り直された訂正の下書きが開いた：知らせに「別の訂正の下書き」と書き、面を知らせまで送り、フォーカスを body に落とさない', async () => {
    const server = new Fake([correctionRow()], [finalizedRow(1)])
    await open()
    server.drafts = [correctionRow({ attemptNumber: 2 })]
    screen.getByRole('button', { name: '下書きを破棄する' }).focus()
    const dialog = await discardDialog()
    let arrive: () => void = () => undefined
    server.listWaits = new Promise<void>((resolve) => (arrive = resolve))
    await submit(dialog)
    expect(document.activeElement?.textContent).toMatch(/訂正の下書きを破棄しました/)
    await act(async () => arrive())
    await settle()
    const notice = screen.getByText(/訂正の下書きを破棄しました（10:03）。記録は第1版のままです。今は別の訂正の下書き（第2版）を開いています。内容を確かめてください。/)
    expect(document.activeElement?.contains(notice)).toBe(true)
    expect(document.activeElement).not.toBe(document.body)
  })

  it('残る下書きがない破棄の後も、フォーカスは「破棄しました」の知らせへ移る（body に落とさない）', async () => {
    const server = new Fake([draftRow()])
    await open()
    server.drafts = []
    screen.getByRole('button', { name: '下書きを破棄する' }).focus()
    await submit(await discardDialog())
    expect(document.activeElement?.textContent).toMatch(/下書きを破棄しました/)
    expect(document.activeElement).not.toBe(document.body)
  })

  it('破棄の応答がなく、確かめたら別の画面で確定されて訂正が始まっていた：確定されたことと、今は訂正の下書きを開いていることを書く', async () => {
    const server = new Fake([draftRow()])
    await open()
    server.discard = () => Promise.reject(new TypeError('network'))
    server.finalized = [finalizedRow(1)]
    server.drafts = [correctionRow()]
    await submit(await discardDialog())
    expect(S().value).toBe('訂正の書きかけ')
    expect(screen.getByText(/この記録は、既に確定されています（別の画面で確定した可能性があります）。今は訂正の下書き（第2版）を開いています。内容を確かめてください。/)).toBeTruthy()
    expect((await discardDialog()).textContent).toMatch(/とは別の下書きです/)
  })

  it('両方で変わった欄で、自分で別の画面の文を選んだ同じ下書きには書かない', async () => {
    const server = new Fake([draftRow()])
    await open()
    server.save = () => problem('draft-revision-conflict')
    server.drafts = [draftRow({ revision: 3, subjective: '別の画面で保存した文' })]
    change(S(), 'この画面の文')
    await press('下書きを保存する')
    fireEvent.click(sides('S（患者の訴え）').other)
    await press(resumeName)
    expect(S().value).toBe('別の画面で保存した文')
    expect((await discardDialog()).textContent).not.toMatch(/別の下書き/)
  })

  it('確定はできたが、その後の読み直しに失敗した：確定できたことも出す', async () => {
    const server = new Fake([draftRow()])
    await open()
    server.finalize = () => {
      server.listFails = true
      return json({ versionId: 'v-1', versionNumber: 1, finalizedAt: at, encounterStatus: 'examination_finished' })
    }
    await press('内容を確かめて確定する')
    await press('確定する')
    expect(screen.getByText(/診察画面を開けませんでした/)).toBeTruthy()
    expect(screen.getByText(/確定しました（10:03）/)).toBeTruthy()
    expect(document.activeElement).not.toBe(document.body)
  })
})

describe('HZ-102：画面が消えた後（ロックなど）に届いた応答で、次にログインした人の名前の操作・閲覧を送らない（#1201。PR #1221 のセキュリティ R1・P1）', () => {
  /** 答えを1回だけ止める。 */
  const held = () => {
    let answer: (r: Response) => void = () => undefined
    const wait = new Promise<Response>((resolve) => (answer = resolve))
    return { wait, answer: async (r: Response) => { await act(async () => answer(r)); await settle() } }
  }

  it.each(['失敗した', '通った'])('最初の保存（記録の作成）が%s。その前から順番を待っていた保存を、画面が消えた後に送らない', async (how) => {
    const server = new Fake([])
    await open()
    const create = held()
    server.create = () => create.wait
    server.save = () => json({ revision: 2, lastDraftedAt: at, clinicalAtOutsideServiceDate: false, quotations: [] })
    change(S(), '前の医師が書いた文')
    fireEvent.blur(S())
    change(S(), '前の医師が書いた文の続き')
    await press('内容を確かめて確定する') // 2つ目の保存が順番を待つ
    cleanup()
    const before = server.calls.length
    await create.answer(how === '通った' ? json({ recordId: 'r-9', revision: 1 }, 201) : problem('internal-error', {}, 500))
    const after = server.calls.slice(before)
    expect(after.filter((c) => c.method === 'POST'), '記録を作り直さない').toEqual([])
    expect(after.map((c) => c.body.subjective), '続きを送らない').not.toContain('前の医師が書いた文の続き')
    expect(after.filter((c) => c.method === 'GET'), '読み直さない').toEqual([])
  })

  it('［訂正する］が断られ、書き始めた文の保存を待って読み直すところで画面が消えた：読み直さない', async () => {
    const server = new Fake([], [finalizedRow(1)])
    const save = held()
    server.save = () => save.wait
    await open('訂正する')
    let arrive: () => void = () => undefined
    server.listWaits = new Promise<void>((resolve) => (arrive = resolve))
    await press('訂正する')
    await press('この受付に新しい記録を書く')
    change(S(), '前の医師が書いた文')
    fireEvent.blur(S())
    await settle()
    await act(async () => arrive())
    await settle()
    cleanup()
    const before = server.calls.length
    await save.answer(json({ revision: 2, lastDraftedAt: at, clinicalAtOutsideServiceDate: false, quotations: [] }))
    expect(server.calls.slice(before)).toEqual([])
  })

  it.each(['保存', '確定'])('%sの応答が、画面が消えた後に届いた：記録を読み直さない', async (what) => {
    const server = new Fake([draftRow()])
    await open()
    const reply = held()
    if (what === '保存') {
      server.save = () => reply.wait
      change(S(), '前の医師が書いた文')
      fireEvent.blur(S())
    } else {
      server.finalize = () => reply.wait
      await press('内容を確かめて確定する')
      await press('確定する')
    }
    cleanup()
    const before = server.calls.length
    await reply.answer(what === '保存' ? problem('draft-already-finalized') : json({ versionId: 'v-1', versionNumber: 1, finalizedAt: at, encounterStatus: 'examination_finished' }))
    expect(server.calls.slice(before)).toEqual([])
  })

  it('破棄の窓で［破棄する］を押し、保存の終わりを待つ間に画面が消えた：破棄を送らない', async () => {
    const server = new Fake([draftRow()])
    await open()
    const save = held()
    server.save = () => save.wait
    change(S(), '前の医師が書いた文')
    fireEvent.blur(S())
    await press('下書きを破棄する')
    change(screen.getByLabelText(/破棄の理由/), '架空の理由')
    await press('破棄する')
    cleanup()
    await save.answer(json({ revision: 3, lastDraftedAt: at, clinicalAtOutsideServiceDate: false, quotations: [] }))
    expect(server.bodies(/\/discard$/)).toEqual([])
  })
})

describe('REQ-324・HZ-104：追記の下書き（#1183）', () => {
  it('確定できたか分からないまま［やめる］と、別の画面で確定して訂正が始まっていた：「まだ確定されていません」と書かない', async () => {
    const { server } = await openHistory({ originals: [original('r-1', 'e-1', '2026-11-20T01:00:00Z', '架空の訴え', { addenda: [newDraft('a-1', { subjective: '追記の文' })] })] })
    await pressAddendum(buttonIn(must(draftCard('a-1'), '追記の下書き'), '確定へ進む'))
    server.intercept = (c) => (c.url.endsWith('/finalize') ? 'lost-before' : undefined)
    await pressAddendum(buttonIn(await addendumDialog('追記を確定する'), '確定する'))
    Object.assign(must(server.find('a-1'), 'a-1').a, correcting(addendum('a-1', { subjective: '追記の文' }), { reason: '別の画面の理由' }))
    await pressAddendum(buttonIn(await addendumDialog('追記を確定する'), 'やめる'))
    await screen.findByText(/への追記の下書きは、確定されたか破棄されています。/)
    expect(document.body.textContent).not.toContain('まだ確定されていません')
  })
})
