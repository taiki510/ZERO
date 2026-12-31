// #821(2)（リスクA）の受入テスト（実装前。テスト担当）：病名の面。
// 正本：#821 のコメント【画面の設計】（2026-12-30）の3節・7節、docs/specs/diseases-ui.md 4節・14節、ui-guidelines.md UI-2-6・UI-3-10・UI-6-10・UI-7-6、visual-design.md VD-5-1・VD-5-14・5.5節。
// 表の幅・見出しの留まり・ボタンの間は、本物のブラウザで測る（web/e2e/disease-table-layout.e2e.ts）。取消の窓の中身・失敗の扱いは diseases.cancel.test.tsx が既に確かめているので重ねない。
// 共通の表かは、行の data-row-key と行の名前（aria-label）で、共通のボタンかは data-variant で照らす。
// 画面の試験には Pending を外から外す仕組みがないので、実装前に落ちる試験は PR の本文に一覧にした。架空の患者・架空の病名だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { DiseasePanel } from './DiseasePanel'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 40000 })

const TODAY = '2026-12-18'
beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] })
  vi.setSystemTime(new Date('2026-12-18T01:30:00Z'))
})
afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

// ---- 偽のサーバー（diseases.md 6節・15.5 の形。病名の版と取消を覚え、患者・受付・版が違えば本物と同じ符号で断る） ----

type Json = Record<string, unknown>
type Outcome = 'none' | 'cured'
type Disease = { readonly id: string; readonly name: string; readonly coded: boolean; version: number; primary: boolean; suspected: boolean; startedOn: string; outcome: Outcome; outcomeOn: string | null; cancelled: boolean }
const make = (id: string, name: string, over: Partial<Disease> = {}): Disease => ({ id, name, coded: true, version: 1, primary: false, suspected: false, startedOn: '2026-12-10', outcome: 'none', outcomeOn: null, cancelled: false, ...over })
const cured = { outcome: 'cured', outcomeOn: '2026-12-15' } as const

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const at = '2026-12-10T01:12:00Z'
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string, extra: Json = {}) => json({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
const lost = (): Response => {
  throw new TypeError('network')
}

function serve(diseases: Disease[]) {
  const sent: { readonly url: string; readonly method: string; readonly body: Json }[] = []
  /** 次の答えの差し替え（書き込まない）。 */
  const answers: { list: (() => Response)[]; write: (() => Response)[] } = { list: [], write: [] }
  const versionId = (d: Disease) => `${d.id}-v${d.version}`
  const version = (d: Disease) => ({
    diseaseId: d.id, versionId: versionId(d), versionNumber: d.version, changeKind: d.version === 1 ? 'added' : 'updated', correctionReason: null,
    name: d.coded ? { coded: true, code: `Z-${d.id}`, claimCode: '9000003', name: d.name, releaseId: 'rel-cur', source: 'ZERO架空マスタ', version: '2026.12.2' } : { coded: false, name: d.name },
    modifiers: [], displayName: d.name, startedOn: d.startedOn, suspected: d.suspected, primary: d.primary, outcome: d.outcome, outcomeOn: d.outcomeOn,
    finalizedBy: doctor, finalizedAt: at, encounterId: 'e-0', availability: 'ok', changedInThisEncounter: false, lastCorrectedVersionNumber: null,
  })
  const context = { encounterId: 'e-1', patientId: 'p-1' }
  const list = () => ({
    ...context,
    current: diseases.filter((d) => !d.cancelled).map(version),
    cancelled: diseases.filter((d) => d.cancelled).map((d) => ({
      diseaseId: d.id, versionNumber: d.version, displayName: d.name, startedOn: d.startedOn, outcome: d.outcome, outcomeOn: d.outcomeOn,
      cancellation: { cancelledAt: at, cancelledBy: doctor, cause: 'other', reason: '架空の理由', cancelledVersionNumber: d.version, encounterId: 'e-1' },
    })),
  })
  const preview = (d: Disease) => ({
    ...context,
    encounter: { serviceDate: TODAY, acceptedAt: '2026-12-18T00:55:00Z', status: 'in_examination' },
    disease: { diseaseId: d.id, versionId: versionId(d), versionNumber: d.version, displayName: d.name, coded: d.coded, startedOn: d.startedOn, suspected: d.suspected, primary: d.primary, outcome: d.outcome, outcomeOn: d.outcomeOn },
    createdEncounter: { encounterId: 'e-1', serviceDate: TODAY, createdInThisEncounter: true },
    versions: [{ versionNumber: 1, changeKind: 'added', encounterId: 'e-1', serviceDate: TODAY, finalizedAt: at }],
    addableEncounters: [{ encounterId: 'e-1', serviceDate: TODAY, status: 'in_examination' }],
    sentEncounters: [],
  })
  const write = (d: Disease, action: string, body: Json): Response => {
    if (body.patientId !== 'p-1' || body.encounterId !== 'e-1') return problem(409, 'disease-context-mismatch')
    if (d.cancelled) return problem(409, 'disease-already-cancelled')
    if ((action === 'cancel' ? body.versionId : body.expectedVersionId) !== versionId(d)) return problem(409, 'disease-version-conflict', { currentVersionNumber: d.version })
    if (action === 'cancel') {
      d.cancelled = true
      return json({ diseaseId: d.id, cancelledAt: at, cause: body.cause, encounterId: 'e-1', sentEncounterCount: 0 })
    }
    const next = body.disease as { startedOn: string; suspected: boolean; primary: boolean; outcome: { kind: Outcome; on?: string } }
    Object.assign(d, { version: d.version + 1, startedOn: next.startedOn, suspected: next.suspected, primary: next.primary, outcome: next.outcome.kind, outcomeOn: next.outcome.on ?? null })
    return json({ diseaseId: d.id, versionId: versionId(d), versionNumber: d.version, finalizedAt: at })
  }
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {}
      sent.push({ url, method, body })
      if (/^\/api\/encounters\/e-1\/diseases(\?|$)/.test(url) && method === 'GET') return (answers.list.shift() ?? (() => json(list())))()
      const [, id, action] = /^\/api\/diseases\/([^/]+)\/(versions|cancellation-preview|cancel)(?:\?|$)/.exec(url) ?? []
      const d = diseases.find((x) => x.id === id)
      if (d === undefined) return problem(404, 'not-found')
      if (method === 'POST') return (answers.write.shift() ?? (() => write(d, action, body)))()
      if (action === 'versions') return json({ ...context, diseaseId: d.id, versions: [version(d)], cancellation: null })
      return json(preview(d))
    }),
  )
  return { diseases, answers, sent, writes: () => sent.filter((s) => s.method === 'POST') }
}

// ---- 画面の操作 ----

/** 応答と描画が落ち着くまで待つ（描画は act の終わりに進むので、短い act に分ける）。 */
const settle = async () => {
  for (let i = 0; i < 8; i++) await act(async () => void (await new Promise((r) => setTimeout(r, 0))))
}
const taro = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male', age: 46, hasSameKana: true } as unknown as PatientDetail
async function open(diseases: Disease[], prepare: (server: ReturnType<typeof serve>) => void = () => undefined) {
  const server = serve(diseases)
  prepare(server)
  render(
    <DiseasePanel
      encounterId="e-1" patient={taro} encounterStatus="in_examination" serviceDate={TODAY} encounterLine="本日 09:55 受付　糖尿病内科　担当 架空 一郎　再診" accessReason={null}
      onSummary={() => undefined} onDirtyChange={() => undefined}
    />,
  )
  await settle()
  return server
}

const squeeze = (text: string | null | undefined) => (text ?? '').replace(/\s+/g, '')
const page = () => squeeze(document.body.textContent)
const press = async (el: HTMLElement) => {
  expect(el.matches(':disabled') || el.getAttribute('aria-disabled') === 'true', `［${el.textContent}］が押せない`).toBe(false)
  fireEvent.click(el)
  await settle()
}
const button = (scope: HTMLElement, name: string) => within(scope).getByRole<HTMLButtonElement>('button', { name })
const table = (caption: string) => screen.getAllByRole('table').find((t) => squeeze(t.querySelector('caption')?.textContent).startsWith(caption))
/** 病名の一覧の、病名の名前の行（見出しの行を除く）。 */
const rowsOf = (name: string) => [...document.querySelectorAll<HTMLElement>('table tbody tr')].filter((tr) => tr.closest('section')?.getAttribute('aria-label') === '病名の一覧' && squeeze(tr.textContent).includes(name))
function row(name: string): HTMLElement {
  const found = rowsOf(name)
  expect(found, `「${name}」の行が1つでない`).toHaveLength(1)
  return found[0]
}
/** 行の文字のうち、ボタンの文字を除いたもの（［主病・疑いを変える］を印と読まない）。 */
function wordsOf(tr: HTMLElement): string {
  const copy = tr.cloneNode(true) as HTMLElement
  for (const b of copy.querySelectorAll('button')) b.remove()
  return squeeze(copy.textContent)
}
async function showClosed() {
  const b = screen.queryAllByRole('button', { name: '表示する' }).find((x) => squeeze(x.parentElement?.textContent).startsWith('転帰済み'))
  if (b !== undefined) await press(b)
}
const NEXT = '内容を確かめて確定する'
/** 入力の段（病名を付ける・転帰・主病と疑い・訂正）。 */
const form = () => screen.getByRole('button', { name: NEXT }).closest('section')!
const plain = (scope: ParentNode) => [...scope.querySelectorAll('button')].filter((b) => !b.hasAttribute('data-variant')).map((b) => b.getAttribute('aria-label') ?? b.textContent)
const variant = (scope: HTMLElement, name: string) => button(scope, name).dataset.variant

const [A, B, C, D, E, F] = ['架空病名ア', '架空病名イ', '架空病名ウ', '架空病名エ', '架空病名オ', '架空病名カ']

describe('#821(2) 病名の表を共通の表で作る（visual-design.md 5.5節、UI-3-10、UI-4-1。HZ-125・HZ-128 のうち、行の病名と印の見分け）', () => {
  const four = () => [make('dz-1', A, { primary: true }), make('dz-2', B, { suspected: true }), make('dz-3', C, { coded: false }), make('dz-4', D, cured)]

  it('継続中と転帰済みの表が、件数の入った名前で別々に出る。行は病名のIDで決まり、行の読み上げの名前にその病名が入る', async () => {
    await open(four())
    await showClosed()
    for (const [caption, ids] of [['継続中（3件）', ['dz-1', 'dz-2', 'dz-3']], ['転帰済み（1件）', ['dz-4']]] as const) {
      const t = table(caption)
      expect(t, `「${caption}」の表がない`).toBeDefined()
      expect([...t!.querySelectorAll('tbody tr')].map((tr) => tr.getAttribute('data-row-key')).sort()).toEqual([...ids])
      const heads = within(t!).getAllByRole('columnheader').map((h) => squeeze(h.textContent))
      expect(heads).toEqual(expect.arrayContaining(['病名', '開始日']))
    }
    for (const [name, id] of [[A, 'dz-1'], [B, 'dz-2'], [C, 'dz-3'], [D, 'dz-4']]) {
      expect(row(name).getAttribute('data-row-key')).toBe(id)
      expect(row(name).getAttribute('aria-label')).toContain(name)
    }
  })

  it('主病・疑い・マスタにない病名の印は、その病名の行だけに文字で出る。転帰と転帰日も行に出る', async () => {
    await open(four())
    await showClosed()
    const marks = ['主病', '疑い', 'マスタにない病名']
    const expected: [string, string[]][] = [[A, ['主病']], [B, ['疑い']], [C, ['マスタにない病名']], [D, []]]
    for (const [name, own] of expected) expect(marks.filter((m) => wordsOf(row(name)).includes(m)), name).toEqual(own)
    expect(wordsOf(row(D))).toContain('治ゆ')
    expect(wordsOf(row(D))).toContain('2026/12/15')
  })

  it('確定した後：フォーカスは、その病名の行（転帰済みに移った行でも）にあり、確定の知らせもその行だけに出る（UI-7-6）', async () => {
    const server = await open([make('dz-1', A), make('dz-2', B), make('dz-3', C, cured)])
    await press(button(row(A), '転帰を付ける'))
    fireEvent.change(within(form()).getByRole('combobox', { name: '転帰' }), { target: { value: 'cured' } })
    fireEvent.change(within(form()).getByLabelText(/^転帰日/), { target: { value: '2026/12/17' } })
    await press(button(form(), NEXT))
    await press(button(await screen.findByRole('dialog'), '確定する'))
    expect(server.diseases[0].outcome).toBe('cured')
    await waitFor(() => expect(document.activeElement?.closest('tr')).toBe(row(A)))
    expect(table('転帰済み（2件）')!.contains(row(A))).toBe(true)
    expect(wordsOf(row(A))).toContain('確定しました')
    for (const other of [B, C]) expect(wordsOf(row(other))).not.toContain('確定しました')
  })
})

describe('#821(2) 病名の面のボタンの作りと重さ（VD-5-1・VD-5-14、UI-2-6）', () => {
  it('行の［取消にする］［訂正する］は重い操作の形。［履歴を見る］は重い形でも塗りでもない。［取消にする］は行の最後にある', async () => {
    await open([make('dz-1', A), make('dz-2', B, cured)])
    await showClosed()
    for (const name of [A, B]) {
      const r = row(name)
      expect([variant(r, '取消にする'), variant(r, '訂正する')], name).toEqual(['heavy', 'heavy'])
      expect(['normal', 'quiet']).toContain(variant(r, '履歴を見る'))
      expect(within(r).getAllByRole('button').at(-1)?.textContent).toBe('取消にする')
      expect(r.querySelectorAll('button.primary, button[data-variant="primary"]')).toHaveLength(0)
    }
  })

  it('一覧・取消の段・版の履歴・読み込みの失敗のボタンは、すべて共通の部品', async () => {
    await open([make('dz-1', A), make('dz-2', B, cured), make('dz-3', C, { cancelled: true })], (s) => s.answers.list.push(lost))
    expect(plain(document)).toEqual([])
    await press(button(document.body, '読み直す'))
    await showClosed()
    await press(button(row(A), '履歴を見る'))
    button(screen.getByRole('region', { name: '病名の版の履歴' }), '閉じる')
    expect(plain(document)).toEqual([])
  })

  it.each([
    ['病名を付ける', () => document.body],
    ['転帰を付ける', () => row(C)],
    ['主病・疑いを変える', () => row(C)],
    ['訂正する', () => row(C)],
  ])('［%s］で開く段：ボタンはすべて共通の部品で、［内容を確かめて確定する］は重い操作の形、［閉じる］は重い形でも塗りでもない', async (name, scope) => {
    await open([make('dz-3', C, { coded: false })])
    await press(button(scope(), name))
    expect(variant(form(), NEXT)).toBe('heavy')
    expect(['normal', 'quiet']).toContain(variant(form(), '閉じる'))
    expect(plain(form())).toEqual([])
  })

  it('確定の窓：［確定する］は重い操作の形、［やめる］は通常の形。結果が分からない後の［確定されたか確かめる］も重い操作の形で、別の画面で変えられた後の段のボタンも共通の部品', async () => {
    const server = await open([make('dz-1', A)])
    const toDialog = async () => {
      await press(button(form(), NEXT))
      return screen.findByRole('dialog')
    }
    await press(button(row(A), '主病・疑いを変える'))
    fireEvent.click(within(form()).getByRole('checkbox', { name: /主病/ }))
    const d = await toDialog()
    expect([variant(d, '確定する'), variant(d, 'やめる'), plain(d)]).toEqual(['heavy', 'normal', []])
    server.answers.write.push(lost)
    await press(button(d, '確定する'))
    expect([variant(d, '確定されたか確かめる'), plain(d)]).toEqual(['heavy', []])
    server.answers.write.push(() => problem(409, 'disease-version-conflict', { currentVersionNumber: 2 }))
    await press(button(d, '確定されたか確かめる'))
    button(form(), '今の版をもとにやり直す')
    button(form(), '入力を捨てる')
    expect(plain(document)).toEqual([])
  })
})

describe('#821(2) 病名がないことと、読めなかったことを取り違えない（設計7節、UI-6-10。HZ-125）', () => {
  const NONE = '病名はまだありません'

  it('継続中が0件で、転帰済みがある：「病名はまだありません」と書かず、継続中が0件であることと、転帰済みの病名が分かる', async () => {
    await open([make('dz-1', A, cured)])
    expect(page()).not.toContain(NONE)
    expect(page()).toContain('継続中（0件）')
    expect(page()).toContain('転帰済み（1件）')
    await showClosed()
    expect(table('転帰済み（1件）')!.contains(row(A))).toBe(true)
  })

  it('病名が1つもない：「病名はまだありません」を1回だけ、患者の氏名つきで出す。表は出さない', async () => {
    await open([])
    expect(page().split(NONE)).toHaveLength(2)
    expect(page()).toContain(`架空太郎さんの${NONE}`)
    expect(screen.queryByRole('table')).toBeNull()
  })

  it.each<[string, () => Response]>([
    ['応答がない', lost],
    ['500', () => problem(500, 'internal-error')],
    ['403（権限がない）', () => problem(403, 'forbidden')],
    ['別の患者の一覧が返った', () => json({ encounterId: 'e-1', patientId: 'p-2', current: [], cancelled: [] })],
  ])('一覧を読めない（%s）：表も「まだありません」も出さず、読み込めなかったことを出す', async (_, answer) => {
    await open([make('dz-1', A)], (s) => s.answers.list.push(answer))
    expect(page()).toContain('病名を読み込めませんでした')
    expect(page()).not.toContain(NONE)
    expect([screen.queryByRole('table'), rowsOf(A).length]).toEqual([null, 0])
  })
})

describe('#821(2) 押した行の病名だけが変わる（操作の順番を乱数で入れ替える。HZ-125・HZ-152 のうち、同じ患者の別の病名の行を取り違えない分）', () => {
  const randomOf = (seed: number) => () => (seed = (seed * 1664525 + 1013904223) % 4294967296) / 4294967296
  const ops = ['転帰を付ける', '主病・疑いを変える', '訂正する', '履歴を見る', '取消にする', '取消をやめる'] as const
  type Op = (typeof ops)[number]

  it.each([821, 1500])('種 %i：並びの変わる表のどの行のボタンを押しても、段・窓・送った先・変わる病名が、その行の病名と同じ', async (seed) => {
    const random = randomOf(seed)
    const names = [A, B, C, D, E, F]
    const server = await open(names.map((n, i) => make(`dz-${i + 1}`, n, i === 5 ? cured : { startedOn: `2026-12-0${i + 1}` })))
    const done = Object.fromEntries(ops.map((op) => [op, 0])) as Record<Op, number>
    const log: string[] = []
    for (let step = 0; step < 30; step++) {
      await showClosed()
      const live = server.diseases.filter((d) => !d.cancelled)
      if (live.length === 0) break
      const d = live[Math.floor(random() * live.length)]
      let op = ops[Math.floor(random() * ops.length)]
      if (op === '主病・疑いを変える' && d.outcome !== 'none') op = '履歴を見る'
      if (op === '取消にする' && live.length <= 3) op = '取消をやめる'
      log.push(`${op}:${d.id}`)
      const story = `種 ${seed}：${log.join(' → ')}`
      const before = JSON.stringify(server.diseases.filter((x) => x !== d))
      const version = `${d.id}-v${d.version}`
      const count = server.writes().length
      /** 段・窓に出ている病名は、押した行のものだけ。 */
      const onlyThis = (el: HTMLElement) => expect(names.filter((n) => squeeze(el.textContent).includes(n)), `出ている病名が違う。${story}`).toEqual([d.name])
      let written = true
      if (op === '履歴を見る') {
        await press(button(row(d.name), op))
        const h = screen.getByRole('region', { name: '病名の版の履歴' })
        onlyThis(h)
        expect(server.sent.at(-1)?.url, story).toContain(`/api/diseases/${d.id}/versions`)
        await press(button(h, '閉じる'))
        written = false
      } else if (op === '取消にする' || op === '取消をやめる') {
        await press(button(row(d.name), '取消にする'))
        const w = await screen.findByRole('dialog')
        onlyThis(w)
        if (op === '取消をやめる') {
          await press(button(w, 'やめる'))
          written = false
        } else {
          fireEvent.click(within(w).getByRole('radio', { name: /その他/ }))
          fireEvent.change(within(w).getByLabelText(/理由（1〜500文字/), { target: { value: '架空の理由' } })
          for (const c of within(w).queryAllByRole<HTMLInputElement>('checkbox')) if (!c.checked) fireEvent.click(c)
          await press(button(w, '取消にする'))
        }
      } else {
        await press(button(row(d.name), op))
        const s = form()
        expect(squeeze(within(s).getAllByRole('heading')[0].textContent), story).toContain(`：${d.name}（第${d.version}版）`)
        if (op === '転帰を付ける') {
          const next = d.outcome === 'none' ? 'cured' : 'none'
          fireEvent.change(within(s).getByRole('combobox', { name: '転帰' }), { target: { value: next } })
          if (next === 'cured') fireEvent.change(within(s).getByLabelText(/^転帰日/), { target: { value: '2026/12/17' } })
        } else if (op === '主病・疑いを変える') {
          fireEvent.click(within(s).getByRole('checkbox', { name: /主病/ }))
        } else {
          fireEvent.change(within(s).getByLabelText(/^開始日/), { target: { value: d.startedOn === '2026-11-20' ? '2026/11/21' : '2026/11/20' } })
          fireEvent.change(within(s).getByLabelText('訂正の理由'), { target: { value: '架空の理由' } })
        }
        await press(button(s, NEXT))
        const w = await screen.findByRole('dialog')
        onlyThis(w)
        await press(button(w, '確定する'))
      }
      done[op]++
      expect(screen.queryByRole('dialog'), `窓が残っている。${story}`).toBeNull()
      const writes = server.writes()
      expect(writes, `送った数が違う。${story}`).toHaveLength(count + (written ? 1 : 0))
      if (written) {
        const { url, body } = writes[count]
        expect([url, body.patientId, body.encounterId, body.versionId ?? body.expectedVersionId], `送った先が違う。${story}`).toEqual([`/api/diseases/${d.id}/${op === '取消にする' ? 'cancel' : 'versions'}`, 'p-1', 'e-1', version])
      }
      expect(JSON.stringify(server.diseases.filter((x) => x !== d)), `ほかの病名が変わった。${story}`).toBe(before)
      await showClosed()
      // どの順番でも、行の印・転帰は、その病名のサーバーの値と同じ。取消した病名は今の病名の表に出ない
      for (const x of server.diseases) {
        expect(rowsOf(x.name), `${x.id} の行の数が違う。${story}`).toHaveLength(x.cancelled ? 0 : 1)
        if (x.cancelled) continue
        const words = wordsOf(row(x.name))
        expect([words.includes('主病'), words.includes('治ゆ'), words.includes(squeeze(x.startedOn.replaceAll('-', '/')))], `${x.id} の行の中身が違う。${story}`).toEqual([x.primary, x.outcome === 'cured', true])
      }
    }
    expect(Object.entries(done).filter(([, n]) => n === 0), '起きていない操作がある').toEqual([])
  })
})
