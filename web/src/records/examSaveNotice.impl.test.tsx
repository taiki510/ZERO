// 診察の記録の保存の失敗の知らせの、細かい分かれ（#1361。UI-4-7・UI-7-6・UI-7-9）。受入テスト examSaveNotice.acceptance.test.tsx が見ていない場面を確かめる：
// 同じ文の、ほかの操作の知らせ／続きを手で消した・読めない日時が残る／下書きが取消で替わる／別の画面での保存との衝突などで書けなくなったときのフォーカスと帯の文／
// 保存できて消える診療の日時の欄／衝突の後に残す内容を選んだとき／［状態を戻す］の前の保存。
// 架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { useEffect } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { PermissionContext } from '../auth/permissions'
import type { PatientDetail } from '../patients/api'
import { ExamScreen } from './ExamScreen'

// 処方の面は、「保存できない入力があり、通信をせずに保存を断る」形だけに替える（処方の面は open の stoppedRx のときだけ出る）
vi.mock('../prescriptions/PrescriptionPanel', async (importOriginal) => ({
  ...(await importOriginal<typeof import('../prescriptions/PrescriptionPanel')>()),
  PrescriptionPanel: function StoppedPrescriptions({ registerFlush, onDirtyChange }: { registerFlush: (flush: (() => Promise<boolean>) | null) => void; onDirtyChange: (dirty: boolean) => void }) {
    useEffect(() => {
      registerFlush(() => Promise.resolve(false))
      onDirtyChange(true)
    }, [registerFlush, onDirtyChange])
    return null
  },
}))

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
// 500 の失敗の知らせ（#1508：サーバーで保存が終わっていることがあるので「保存できませんでした」と言い切らない）
const cannotTell = '保存できたか確かめられませんでした。入力は残っています。'
/** 失敗の知らせと帯のどれか（消えたことを照らすため、結果が分からないときの文も入れる。#1521） */
const anyFailure = /保存できませんでした|保存できたか確かめられませんでした|保存できたか不明/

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
        return reply({ encounterId: 'e-1', patientId: 'p-1', serviceDate: '2026-12-12', acceptedAt, department: { id: 'dep-1', code: '01', name: '内科' }, attendingPhysician: doctor, visitKind: 'return', status: 'in_examination', statusSequence: 2, everExaminationFinished: false, manualRevertCount: 0, revert: { to: 'accepted', operation: 'appointment.manage', blockedBy: null }, openWork: [] })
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
/** revert：［状態を戻す］を出す。stoppedRx：処方の面に、通信をせずに保存を断る入力がある。 */
async function open({ revert = false, stoppedRx = false } = {}) {
  render(
    <PermissionContext value={new Set(revert ? ['appointment.manage'] : [])}>
      <ExamScreen
        encounterId="e-1" patient={patient} onBack={() => undefined} onDirtyChange={() => undefined} registerFlush={() => undefined}
        onReopen={revert ? () => undefined : undefined} canPrescribe={stoppedRx}
      />
    </PermissionContext>,
  )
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
/** 下の帯の、保存の状態の文。 */
const saveState = () => document.querySelector<HTMLElement>('footer .save-state')!
const clinicalLabel = '診療の日'
/** 日付の欄と時刻の欄に入れる（'2026-12-12T09:50' の形で渡す）。 */
function typeClinical(value: string) {
  const [day = '', time = ''] = value.split('T')
  fireEvent.change(screen.getByLabelText(clinicalLabel), { target: { value: day } })
  fireEvent.change(screen.getByLabelText('時刻'), { target: { value: time } })
}
/** ［直す］で診療の日時の欄を開き、欄にフォーカスを置いたまま書き換える。 */
function editClinical(value: string): HTMLInputElement {
  fireEvent.click(screen.getByRole('button', { name: '直す' }))
  const input = screen.getByLabelText<HTMLInputElement>('時刻')
  act(() => input.focus())
  typeClinical(value)
  return input
}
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
    expect(pageText()).toContain(cannotTell)
    write('架空の訴え')
    await settle()
    expect(pageText()).toContain('保存しました（')
    expect(pageText()).not.toMatch(anyFailure)
    write('架空の訴えの直し')
    expect(pageText()).not.toMatch(anyFailure)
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
    typeClinical('')
    await release()
    expect(pageText()).not.toContain('保存しました（')
    expect(pageText()).toContain('保存していない変更があります')
    expect(pageText()).toContain(cannotTell)
  })

  it('新しい記録を作れなかった失敗の後、前に確定した記録を取消にして下書きが替わった：替わった後の欄に、前の失敗の知らせを残さない。書いた文は「保存できなかった入力」に残る', async () => {
    const server = serve(null, true)
    await open()
    fireEvent.click(screen.getByRole('button', { name: 'この受付に新しい記録を書く' }))
    server.creates.push(fail500, fail500, fail500) // 取消の窓を開くと、書いていた欄を離れた保存も失敗する
    write('新しい記録の訴え')
    await pressSave()
    expect(pageText()).toContain(cannotTell)
    fireEvent.click(screen.getByRole('button', { name: '取消にする' }))
    const dialog = await screen.findByRole('dialog', { name: '記録を取消にする' })
    fireEvent.change(within(dialog).getByLabelText(/取消の理由/), { target: { value: '架空の理由' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '取消にする' }))
    await waitFor(() => expect(pageText()).toContain('記録1を取消しました'))
    await settle()
    expect(box('subjective').value).toBe('')
    expect(pageText()).toContain('保存できなかった入力')
    expect(pageText()).toContain('新しい記録の訴え')
    expect(pageText()).not.toContain(cannotTell)
  })
})

describe('#1361 保存の後にフォーカスが body に落ちない（UI-7-6・UI-7-9）', () => {
  const conflictText = /この下書きは、別の画面であなたが .* に保存しています/
  const conflict = (server: ReturnType<typeof serve>) => () => {
    server.mine = { recordId: 'r-1', revision: 7, subjective: '別の画面の訴え' }
    return problem(409, 'draft-revision-conflict', { currentRevision: 7 })
  }

  it.each([
    ['［下書きを保存する］を押した（ボタンが押せなくなる）', () => act(() => saveButton().focus())],
    ['欄を書いている間の保存（欄が並べた表示に替わって消える）', () => act(() => box('subjective').focus())],
    ['診療の日時の欄を書いている間の保存（欄が使えなくなる）', () => void editClinical('2026-12-12T09:50')],
  ])('別の画面での保存と衝突した：%s ときは、衝突の知らせへ移る', async (_, focus) => {
    const server = serve()
    await open()
    act(() => box('subjective').focus())
    write('この画面の訴え')
    server.saves.push(conflict(server))
    focus()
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

  it.each([
    ['ふつうの保存', false],
    ['1回失敗した後の保存', true],
  ])('診療の日時の欄にいる間に保存できた（%s）：欄は閉じて消えるので、同じ所に戻る［直す］へ移る', async (_, failFirst) => {
    const server = serve()
    await open()
    if (failFirst) server.saves.push(fail500)
    const input = editClinical('2026-12-12T09:50')
    if (failFirst) {
      await pressSave()
      expect(pageText()).toContain(cannotTell)
      expect(document.activeElement).toBe(input)
    }
    await pressSave() // fireEvent.click はフォーカスを動かさないので、欄にいる間の自動の保存と同じになる
    expect(saveState().textContent).toMatch(/^保存しました（/)
    expect(screen.queryByLabelText(clinicalLabel)).toBeNull()
    expect(document.activeElement).toBe(screen.getByRole('button', { name: '直す' }))
  })

  it('診療の日時の保存を待つ間に、日時をさらに書き換えた・ほかの欄へ移った：書いている欄からフォーカスを動かさない', async () => {
    const server = serve()
    await open()
    const input = editClinical('2026-12-12T09:50')
    const first = hold(server, okSave)
    await pressSave()
    typeClinical('2026-12-12T09:40')
    await first()
    expect(document.activeElement).toBe(input)
    expect(saveState().textContent).toBe('保存していない変更があります')
    const second = hold(server, okSave)
    await pressSave()
    act(() => box('plan').focus())
    await second()
    expect(saveState().textContent).toMatch(/^保存しました（/)
    expect(screen.queryByLabelText(clinicalLabel)).toBeNull()
    expect(document.activeElement).toBe(box('plan'))
  })

  it('失敗の知らせの文を押した後に保存できた：続きが残って知らせが消えないうちは動かさず、消えるときに保存の状態の文へ移す', async () => {
    const server = serve()
    await open()
    write('架空の訴え')
    server.saves.push(fail500)
    await pressSave()
    const notice = screen.getAllByRole('alert').find((n) => n.textContent?.includes(cannotTell))!.closest<HTMLElement>('[tabindex="-1"]')!
    const release = hold(server, okSave)
    await pressSave()
    write('架空の訴えと続き')
    act(() => notice.focus())
    await release()
    expect(notice.isConnected).toBe(true)
    expect(document.activeElement).toBe(notice)
    await pressSave()
    expect(notice.isConnected).toBe(false)
    expect(document.activeElement).toBe(saveState())
  })

  it('別の画面での保存と衝突した後に［この画面の入力で保存する］を押した：押したボタンが消えるので保存の状態の文へ移り、保存できた後もそこに残る', async () => {
    const server = serve()
    await open()
    write('この画面の訴え')
    server.saves.push(conflict(server))
    await pressSave()
    const mine = screen.getByRole('button', { name: 'この画面の入力で保存する' })
    act(() => mine.focus())
    fireEvent.click(mine)
    await settle()
    expect(box('subjective').value).toBe('この画面の訴え')
    expect(saveState().textContent).toBe('保存していない変更があります')
    expect(document.activeElement).toBe(saveState())
    await pressSave()
    expect(saveState().textContent).toMatch(/^保存しました（/)
    expect(document.activeElement).toBe(saveState())
  })

  it('別の画面での保存と衝突した後に、保存されている内容に切り替えた：押したボタンは窓ごと消えるので、切り替えた後の S の欄へ移る', async () => {
    const server = serve()
    await open()
    write('この画面の訴え')
    server.saves.push(conflict(server))
    await pressSave()
    const toServer = screen.getByRole('button', { name: '保存されている内容に切り替える' })
    act(() => toServer.focus())
    fireEvent.click(toServer)
    const discard = within(await screen.findByRole('dialog', { name: 'この画面の入力を捨てます' })).getByRole('button', { name: '入力を捨てて切り替える' })
    act(() => discard.focus())
    fireEvent.click(discard)
    await settle()
    expect(box('subjective').value).toBe('別の画面の訴え')
    expect(document.activeElement).toBe(box('subjective'))
  })

  it('［状態を戻す］の前の保存に失敗した：待つ間に押せなくなって失われたフォーカスを、［状態を戻す］に戻す', async () => {
    const server = serve()
    await open({ revert: true })
    write('架空の訴え')
    const release = hold(server, fail500)
    const revert = screen.getByRole<HTMLButtonElement>('button', { name: '状態を戻す' })
    act(() => revert.focus())
    fireEvent.click(revert)
    await settle()
    expect(revert.disabled).toBe(true)
    act(() => revert.blur()) // ブラウザは、押せなくなったボタンからフォーカスを外す（jsdom は外さない）
    expect(document.activeElement).toBe(document.body)
    await release()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(pageText()).toContain(cannotTell)
    expect(document.activeElement).toBe(revert)
  })
})

describe('#1361 保存を断られた後に、下の帯を「保存しています…」のまま残さない（UI-4-7）', () => {
  it.each([
    ['別の画面での保存との衝突', (server: ReturnType<typeof serve>) => ((server.mine = { recordId: 'r-1', revision: 7, subjective: '別の画面の訴え' }), problem(409, 'draft-revision-conflict', { currentRevision: 7 })), /この下書きは、別の画面であなたが .* に保存しています/],
    ['書き手でない', () => problem(403, 'not-draft-author'), /この下書きは別の利用者のものなので、保存・確定できません/],
    ['患者・受付の不一致', () => problem(409, 'record-context-mismatch'), /この画面は、開いている患者・受付と合いません/],
    ['受付の取消', () => problem(409, 'encounter-cancelled'), /この受付は取り消されています/],
  ])('%s：帯は「保存できませんでした」になり、フォーカスは理由の知らせへ移る', async (_, answer, reason) => {
    const server = serve()
    await open()
    write('この画面の訴え')
    server.saves.push(() => answer(server))
    act(() => saveButton().focus())
    await pressSave()
    expect(saveState().textContent).toBe('保存できませんでした（上の知らせを見てください）')
    expect(document.activeElement).not.toBe(document.body)
    expect(document.activeElement?.textContent).toMatch(reason)
  })

  it('保存はサーバーに届いて応答だけ失われ、もう一度の保存が衝突した。この画面の入力を選ぶと、サーバーの内容と同じなので送るものはなく、サーバーに保存した時刻で「保存しました」と出す', async () => {
    const server = serve()
    await open()
    write('届いていた訴え')
    server.saves.push(() => {
      server.mine = { recordId: 'r-1', revision: 4, subjective: '届いていた訴え' }
      throw new TypeError('応答が届かない')
    })
    await pressSave()
    expect(pageText()).toContain(cannotTell)
    expect(pageText()).not.toContain('保存できませんでした')
    server.saves.push(() => problem(409, 'draft-revision-conflict', { currentRevision: 4 }))
    await pressSave()
    const mine = screen.getByRole('button', { name: 'この画面の入力で保存する' })
    act(() => mine.focus())
    fireEvent.click(mine)
    await settle()
    expect(saveState().textContent).toBe('保存しました（10:12）')
    expect(saveButton().disabled).toBe(true)
    expect(document.activeElement).toBe(saveState())
    // 続けて書けば、読み直した下書きとして保存できる
    write('届いていた訴えと続き')
    expect(saveState().textContent).toBe('保存していない変更があります')
    await pressSave()
    expect(saveState().textContent).toMatch(/^保存しました（/)
  })
})

describe('#1361 ［状態を戻す］の前の保存で、消える前の失敗の知らせを、戻さなかった理由と数えない', () => {
  it('前の保存の失敗の知らせがあり、記録は保存できたが、処方の面が通信をせずに保存を断った：失敗の知らせは消え、「状態を戻していません」と出す', async () => {
    const server = serve()
    await open({ revert: true, stoppedRx: true })
    write('架空の訴え')
    server.saves.push(fail500)
    await pressSave()
    expect(pageText()).toContain(cannotTell)
    fireEvent.click(screen.getByRole('button', { name: '状態を戻す' }))
    await settle()
    expect(saveState().textContent).toMatch(/^保存しました（/)
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(pageText()).not.toContain(cannotTell)
    expect(pageText()).toContain('保存できなかった入力があるため、状態を戻していません。')
  })
})

describe('#777：診療の日時は日付と時刻の2つの欄（1組の外へ出たときだけ保存する）', () => {
  const sentClinicalAt = () =>
    vi.mocked(fetch).mock.calls.filter(([url]) => String(url).endsWith('/draft')).map(([, init]) => (JSON.parse(String(init?.body)) as { clinicalAt: string }).clinicalAt)
  const openFields = async () => {
    serve()
    await open()
    fireEvent.click(screen.getByRole('button', { name: '直す' }))
    return { day: screen.getByLabelText<HTMLInputElement>('診療の日'), time: screen.getByLabelText<HTMLInputElement>('時刻') }
  }

  it.each([
    ['00:00', '2026-12-12T00:00:00+09:00'],
    ['2359', '2026-12-11T23:59:00+09:00'],
  ])('日付から時刻へ移っても保存せず、欄は閉じない。1組の外へ出ると、日本時間の %s で1回だけ保存する', async (typed, expected) => {
    const { day, time } = await openFields()
    act(() => day.focus())
    fireEvent.change(day, { target: { value: expected.slice(0, 10).replaceAll('-', '') } })
    act(() => time.focus())
    await settle()
    expect(sentClinicalAt()).toEqual([])
    expect(screen.getByLabelText('診療の日')).toBeTruthy()
    fireEvent.change(time, { target: { value: typed } })
    act(() => box('subjective').focus())
    await settle()
    expect(sentClinicalAt()).toEqual([expected])
    expect(screen.queryByLabelText('診療の日')).toBeNull()
    expect(document.activeElement).toBe(box('subjective'))
  })

  it('時刻だけ読めない間は保存を送らず、保存していない入力として残る', async () => {
    const { time } = await openFields()
    act(() => time.focus())
    fireEvent.change(time, { target: { value: '955' } })
    act(() => box('subjective').focus())
    await settle()
    expect(sentClinicalAt()).toEqual([])
    expect(screen.getByText('時刻は 24時間制の 09:55 の形で入れてください。')).toBeTruthy()
    expect(saveState().textContent).toBe('保存していない変更があります')
  })
})
