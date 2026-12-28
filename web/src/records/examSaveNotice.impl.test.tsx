// 診察の記録の保存の失敗の知らせの、細かい分かれ（#1361。UI-4-7・UI-7-6・UI-7-9）。受入テスト examSaveNotice.acceptance.test.tsx が見ていない場面を確かめる：
// 同じ文の、ほかの操作の知らせ／続きを手で消した・読めない日時が残る／下書きが取消で替わる／別の画面での保存との衝突で書けなくなったときのフォーカス。
// 架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { ExamScreen } from './ExamScreen'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const doctor = { staffId: 'd-1', displayName: '架空 一郎' }
const at = '2026-12-12T01:12:00Z'
const acceptedAt = '2026-12-12T00:55:00Z'
const patient = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male' } as unknown as PatientDetail
const blank = { subjective: '', objective: '', assessment: '', plan: '' }

const reply = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string, extra: Record<string, unknown> = {}) => reply({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)
const fail500 = () => problem(500, 'internal-error')

type Answer = () => Response | Promise<Response>
type Mine = { recordId: string; revision: number; subjective: string }

function serve(mine: Mine | null = { recordId: 'r-1', revision: 3, subjective: '前の訴え' }, finalized = false) {
  const server = {
    mine,
    voided: false,
    /** 次の答えの差し替え（保存・記録の作成は、並べた順に1つずつ使う）。 */
    saves: [] as Answer[],
    creates: [] as Answer[],
    discard: fail500 as Answer,
  }
  const saved = () => reply({ revision: 9, lastDraftedAt: at, clinicalAtOutsideServiceDate: false, quotations: [] })
  const version = () => ({
    recordId: 'r-0', versionId: 'v-0', versionNumber: 1, author: doctor, finalizedAt: at, finalizedBy: doctor, clinicalAt: acceptedAt, lastDraftedAt: at,
    ...blank, subjective: '確定した訴え', voiding: server.voided ? { voidedBy: doctor, voidedAt: at, reason: '架空の理由' } : null, rewriteOf: null, quotations: [], addenda: [],
  })
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const post = init?.method === 'POST'
      if (url === '/api/encounters/e-1')
        return reply({ encounterId: 'e-1', patientId: 'p-1', serviceDate: '2026-12-12', acceptedAt, department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'return', status: 'in_examination' })
      if (url === '/api/encounters/e-1/records' && post) return (server.creates.shift() ?? (() => reply({ recordId: 'r-new', revision: 1 }, 201)))()
      if (url === '/api/encounters/e-1/records')
        return reply({
          encounterId: 'e-1', patientId: 'p-1', otherDrafts: [], finalizedVersions: finalized ? [version()] : [],
          myDrafts: server.mine === null ? [] : [{ ...blank, ...server.mine, versionNumber: 1, attemptNumber: 1, clinicalAt: acceptedAt, clinicalAtOutsideServiceDate: false, lastDraftedAt: at, quotations: [], baseVersionId: null, correctionReason: null, rewriteOf: null }],
        })
      if (/^\/api\/records\/r-[^/]+\/draft$/.test(url)) return (server.saves.shift() ?? saved)()
      if (url === '/api/records/r-1/discard') return server.discard()
      if (url === '/api/records/r-0/void') {
        server.voided = true
        return reply({ recordId: 'r-0', versionId: 'v-0', voidedAt: at, encounterRecordsAllVoided: false, encounterStatus: 'in_examination' })
      }
      return new Response('', { status: 404 })
    }),
  )
  return server
}

const settle = () =>
  act(async () => {
    for (let i = 0; i < 6; i++) await new Promise((r) => setTimeout(r, 0))
  })
async function open() {
  render(<ExamScreen encounterId="e-1" patient={patient} onBack={() => undefined} onDirtyChange={() => undefined} registerFlush={() => undefined} />)
  await screen.findByRole('heading', { name: /診察　対象/ })
  await settle()
}
const box = (name: 'subjective' | 'plan') => document.getElementById(`soap-${name}`) as HTMLTextAreaElement
const write = (text: string) => fireEvent.change(box('subjective'), { target: { value: text } })
const saveButton = () => screen.getByRole<HTMLButtonElement>('button', { name: '下書きを保存する' })
async function pressSave() {
  fireEvent.click(saveButton())
  await settle()
}
const pageText = () => document.body.textContent ?? ''
/** 呼ぶまで答えない保存。 */
function hold(server: ReturnType<typeof serve>, answer: Answer) {
  let release: () => void = () => undefined
  const wait = new Promise<void>((resolve) => (release = resolve))
  server.saves.push(async () => {
    await wait
    return answer()
  })
  return async () => {
    release()
    await settle()
  }
}
const okSave = () => reply({ revision: 9, lastDraftedAt: at, clinicalAtOutsideServiceDate: false, quotations: [] })

describe('#1361 保存の失敗の知らせを消すのは、画面の文がすべて保存できたときだけ（UI-4-7）', () => {
  it('ほかの操作の知らせが、保存の失敗と同じ文でも消さない：403 で保存に失敗し、破棄も 403 で断られた後、保存が成功しても、破棄の知らせは残る', async () => {
    const server = serve()
    await open()
    const noPermission = 'この操作の権限がありません。必要なら管理者に頼んでください。'
    write('架空の訴え')
    server.saves.push(() => problem(403, 'forbidden'))
    await pressSave()
    expect(pageText()).toContain(noPermission)
    server.discard = () => problem(403, 'forbidden')
    fireEvent.click(screen.getByRole('button', { name: '下書きを破棄する' }))
    const dialog = await screen.findByRole('dialog', { name: '下書きを破棄する' })
    fireEvent.change(within(dialog).getByLabelText(/破棄の理由/), { target: { value: '架空の理由' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '破棄する' }))
    await settle()
    expect(screen.queryByRole('dialog')).toBeNull()
    await pressSave()
    expect(pageText()).toContain('保存しました（')
    expect(pageText()).toContain(noPermission)
  })

  it('続きが残ったまま保存できた後、続きを手で消して保存済みの文に戻した：「保存しました」と失敗の知らせを並べない。また書いても、前の失敗の知らせは戻らない', async () => {
    const server = serve()
    await open()
    write('架空の訴え')
    server.saves.push(fail500)
    await pressSave()
    const release = hold(server, okSave)
    await pressSave()
    write('架空の訴えと続き')
    await release()
    expect(pageText()).toContain('保存できませんでした。')
    write('架空の訴え')
    await settle()
    expect(pageText()).toContain('保存しました（')
    expect(pageText()).not.toContain('保存できませんでした')
    write('架空の訴えの直し')
    expect(pageText()).not.toContain('保存できませんでした')
  })

  it('保存を待つ間に診療の日時を空にした：保存が成功しても、日時は保存できていないので「保存しました」と出さず、失敗の知らせを残す', async () => {
    const server = serve()
    await open()
    write('架空の訴え')
    server.saves.push(fail500)
    await pressSave()
    fireEvent.click(screen.getByRole('button', { name: '直す' }))
    const release = hold(server, okSave)
    await pressSave()
    fireEvent.change(screen.getByLabelText('診療の日時（日本時間）'), { target: { value: '' } })
    await release()
    expect(pageText()).not.toContain('保存しました（')
    expect(pageText()).toContain('保存していない変更があります')
    expect(pageText()).toContain('保存できませんでした。')
  })

  it('新しい記録を作れなかった失敗の後、前に確定した記録を取消にして下書きが替わった：替わった後の欄に、前の失敗の知らせを残さない。書いた文は「保存できなかった入力」に残る', async () => {
    const server = serve(null, true)
    await open()
    fireEvent.click(screen.getByRole('button', { name: 'この受付に新しい記録を書く' }))
    server.creates.push(fail500, fail500, fail500) // 取消の窓を開くと、書いていた欄を離れた保存も失敗する
    write('新しい記録の訴え')
    await pressSave()
    expect(pageText()).toContain('保存できませんでした。')
    fireEvent.click(screen.getByRole('button', { name: '取消にする' }))
    const dialog = await screen.findByRole('dialog', { name: '記録を取消にする' })
    fireEvent.change(within(dialog).getByLabelText(/取消の理由/), { target: { value: '架空の理由' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '取消にする' }))
    await waitFor(() => expect(pageText()).toContain('記録1を取消しました'))
    await settle()
    expect(box('subjective').value).toBe('')
    expect(pageText()).toContain('保存できなかった入力')
    expect(pageText()).toContain('新しい記録の訴え')
    expect(pageText()).not.toContain('保存できませんでした。')
  })
})

describe('#1361 保存の後にフォーカスが body に落ちない（UI-7-6・UI-7-9）', () => {
  const conflictText = /この下書きは、別の画面であなたが .* に保存しています/
  const conflict = (server: ReturnType<typeof serve>) => () => {
    server.mine = { recordId: 'r-1', revision: 7, subjective: '別の画面の訴え' }
    return problem(409, 'draft-revision-conflict', { currentRevision: 7 })
  }

  it.each([
    ['［下書きを保存する］を押した（ボタンが押せなくなる）', () => saveButton().focus()],
    ['欄を書いている間の保存（欄が並べた表示に替わって消える）', () => box('subjective').focus()],
  ])('別の画面での保存と衝突した：%s ときは、衝突の知らせへ移る', async (_, focus) => {
    const server = serve()
    await open()
    act(() => box('subjective').focus())
    write('この画面の訴え')
    server.saves.push(conflict(server))
    act(() => focus())
    await pressSave()
    expect(screen.getByRole('button', { name: 'この画面の入力で保存する' })).toBeTruthy()
    expect(document.activeElement).not.toBe(document.body) // body の文にも衝突の文が入っているので、先に照らす
    expect(document.activeElement?.textContent).toMatch(conflictText)
  })

  it('別の画面での保存と衝突した：待つ間に、押せる別のボタンへ移っていれば、フォーカスを動かさない', async () => {
    const server = serve()
    await open()
    write('この画面の訴え')
    const release = hold(server, conflict(server))
    await pressSave()
    const back = screen.getByRole('button', { name: '受付一覧に戻る' })
    act(() => back.focus())
    await release()
    expect(pageText()).toMatch(conflictText)
    expect(document.activeElement).toBe(back)
  })

  it('別の画面での保存と衝突した：窓を開いている間は、窓の中のフォーカスが失われていても、後ろの知らせへ移さない', async () => {
    const server = serve()
    await open()
    write('この画面の訴え')
    const release = hold(server, conflict(server))
    await pressSave()
    fireEvent.click(screen.getByRole('button', { name: '下書きを破棄する' }))
    const dialog = await screen.findByRole('dialog', { name: '下書きを破棄する' })
    vi.spyOn(dialog, 'focus').mockImplementation(() => undefined) // 窓がフォーカスを戻す前の、body に落ちた間を作る
    act(() => (document.activeElement as HTMLElement).blur())
    expect(document.activeElement).toBe(document.body)
    await release()
    expect(pageText()).toMatch(conflictText)
    expect(document.activeElement).toBe(document.body)
  })

  it('保存できたときに、押していない別の知らせや別の場所のフォーカスを動かさない：body にあるなら body のまま', async () => {
    serve()
    await open()
    write('架空の訴え')
    act(() => (document.activeElement as HTMLElement | null)?.blur())
    await pressSave()
    expect(pageText()).toContain('保存しました（')
    expect(document.activeElement).toBe(document.body)
  })
})
