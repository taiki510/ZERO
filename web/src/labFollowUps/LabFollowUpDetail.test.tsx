// LF2 結果への対応の詳細（LabFollowUpDetail）の画面の試験のうち、PR #940 のレビューの必須の指摘を直した分。受入テスト（labFollowUps.acceptance.test.tsx）とは別に置く。
// - 訂正後の値を見たと記録する窓が送る resultIds は、7.4 の correctionValues.currentResultIds（今の値の全部）。変わった項目の並べから作らない（コード M1・臨床安全 S1。HZ-573）
// - 窓を開いた後に別の職員が先に対応済みにした 409 は、窓の中で知らせ、読み直した内容を出し、［最新の内容を読み直す］で窓を閉じる（動作確認の必須1。13.8・13.9）
// - 窓の対象の患者の枠に、カナ・生年月日と年齢・性別・同じ読みの印を出す（コード M3。UI-5-1）
// - 対応の記録に［誤記の印を付ける］を置き、理由が空の間は押せない（臨床安全 S2。HZ-571。13.8）
// 架空の患者・架空の検査だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import type { PatientDetail } from '../patients/api'
import { LabFollowUpDetail } from './LabFollowUpDetail'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

const nurse: Session = {
  userId: 'dev-nurse',
  displayName: '架空 看子',
  roles: ['nurse'],
  permissions: ['patient.basic.read', 'record_history.read', 'lab_result.respond'],
  idleTimeoutSeconds: 600, environment: null,
}

const p1 = {
  patientId: 'p-1',
  patientNumber: '0000215',
  name: '架空　夏男',
  nameKana: 'カクウ　ナツオ',
  birthDate: '1961-07-02',
  sex: 'male',
  age: 65,
  hasSameKana: true,
} as unknown as PatientDetail

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

type FollowUp = Record<string, unknown>

function followUp(over: FollowUp = {}): FollowUp {
  return {
    patientId: 'p-1',
    followUpId: 'f-1',
    code: 'phone',
    name: '電話で連絡',
    assigneeRole: 'nurse',
    memo: '架空のメモ：受診を勧める',
    instructedBy: { staffId: 'd-1', displayName: '架空 一郎' },
    instructedAt: '2026-12-16T06:05:00Z',
    collectedOn: '2026-12-14',
    itemNames: 'HbA1c・空腹時血糖',
    state: 'pending',
    attemptCount: 0,
    completion: null,
    withdrawal: null,
    linkUnlinked: null,
    correctionMark: null,
    blockedCorrection: null,
    specimenDoubt: null,
    toldPatient: false,
    toldAt: null,
    toldMethod: null,
    reportReviewState: 'reviewed',
    contactedPatient: null,
    unlinkAcked: null,
    correctionValuesWithheld: false,
    actions: [],
    ...over,
  }
}

type Call = { url: string; method: string; body: Record<string, unknown> | null }
type Handler = (url: string, method: string, body: Record<string, unknown> | null) => Response | undefined

function serve(handler: Handler) {
  const calls: Call[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : null
      calls.push({ url, method, body })
      return handler(url, method, body) ?? json({ type: 'about:blank', status: 404 }, 404)
    }),
  )
  return calls
}

const isDetail = (url: string) => url.startsWith('/api/patients/p-1/lab-followups/f-1')

const settle = (ms = 50) =>
  act(async () => {
    await new Promise((r) => setTimeout(r, ms))
  })

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('訂正後の値を見たと記録する：送る resultIds は今の値の全部（PR #940 のコード M1・臨床安全 S1。HZ-573。6.6 の4）', () => {
  it('2項目のうち1項目だけが訂正された報告で、窓の送る resultIds が応答の currentResultIds（2つ）と一致し、変わった項目の ID だけにならない', async () => {
    const body = followUp({
      correctionMark: { correctionId: 'c-2', importedAt: '2026-12-17T00:12:00Z', changedItemNames: ['HbA1c'] },
      reportReviewState: 'pending-corrected',
      correctionValues: { items: [{ itemName: 'HbA1c', beforeValue: '7.43', afterValue: '9.37', unit: '%', resultId: 'res-hba1c-v2' }], currentResultIds: ['res-fbs-v1', 'res-hba1c-v2'] },
    })
    const calls = serve((url, method) => {
      if (method === 'GET' && isDetail(url)) return json(body)
      if (method === 'POST' && url === '/api/lab-followups/f-1/correction-acks') return json({ followUpId: 'f-1', correctionId: 'c-2' }, 201)
      return undefined
    })
    render(<LabFollowUpDetail patient={p1} session={nurse} followUpId="f-1" />)
    fireEvent.click(await screen.findByRole('button', { name: '訂正後の値を見たと記録する' }))
    const dialog = await screen.findByRole('dialog')
    fireEvent.click(within(dialog).getByRole('button', { name: '訂正後の値を見たと記録する' }))
    await waitFor(() => expect(calls.some((c) => c.method === 'POST')).toBe(true))
    const post = calls.find((c) => c.method === 'POST')!
    expect(post.body?.patientId).toBe('p-1')
    expect(post.body?.correctionId).toBe('c-2')
    expect([...((post.body?.resultIds as string[] | undefined) ?? [])].sort()).toEqual(['res-fbs-v1', 'res-hba1c-v2'])
  })

  it('応答に currentResultIds がない（値を読み込めていない）ときは、窓の［訂正後の値を見たと記録する］を押せず、何も送らない', async () => {
    const body = followUp({
      correctionMark: { correctionId: 'c-2', importedAt: '2026-12-17T00:12:00Z', changedItemNames: ['HbA1c'] },
      correctionValues: { items: [{ itemName: 'HbA1c', beforeValue: '7.43', afterValue: '9.37', unit: '%', resultId: 'res-hba1c-v2' }] },
    })
    const calls = serve((url, method) => (method === 'GET' && isDetail(url) ? json(body) : undefined))
    render(<LabFollowUpDetail patient={p1} session={nurse} followUpId="f-1" />)
    fireEvent.click(await screen.findByRole('button', { name: '訂正後の値を見たと記録する' }))
    const dialog = await screen.findByRole('dialog')
    const action = within(dialog).getByRole('button', { name: '訂正後の値を見たと記録する' }) as HTMLButtonElement
    expect(action.disabled).toBe(true)
    fireEvent.click(action)
    await settle()
    expect(calls.some((c) => c.method === 'POST')).toBe(false)
  })
})

describe('窓を開いた後に別の職員が先に対応済みにした（PR #940 の動作確認の必須1。13.8・13.9。UI-5-2）', () => {
  it('409 lab-followup-completed は窓の中に「〜が先に対応済みにしました」と出し、窓の後ろを読み直し、［最新の内容を読み直す］で窓を閉じて知らせを画面に残す', async () => {
    let detail = followUp()
    const calls = serve((url, method) => {
      if (method === 'GET' && isDetail(url)) return json(detail)
      if (method === 'POST' && url === '/api/lab-followups/f-1/actions') {
        // 別の職員（架空 花子）が先に対応済みにしていた
        detail = followUp({
          state: 'completed',
          completion: { occurredAt: '2026-12-17T04:20:00Z', method: 'phone' },
          actions: [{ actionId: 'a-9', entryKind: 'completion', occurredAt: '2026-12-17T04:20:00Z', method: 'phone', recordedBy: { staffId: 's-9', displayName: '架空 花子' }, recordedAt: '2026-12-17T04:20:30Z' }],
        })
        return json({ type: 'urn:zero:problem:lab-followup-completed', status: 409, title: 'この対応は対応済みです' }, 409)
      }
      return undefined
    })
    const onChanged = vi.fn()
    render(<LabFollowUpDetail patient={p1} session={nurse} followUpId="f-1" onChanged={onChanged} />)
    fireEvent.click(await screen.findByRole('button', { name: '対応済みにする' }))
    const dialog = await screen.findByRole('dialog')
    fireEvent.change(within(dialog).getByLabelText('伝えた方法'), { target: { value: 'phone' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '対応済みにする' }))

    // 窓の中に知らせが出る（窓の後ろでなく）。記録していないこと、入力が残っていることを言う
    expect(await within(dialog).findByText(/架空 花子が先に対応済みにしました（\d{2}:\d{2}）。記録はしていません。/)).toBeTruthy()
    expect(within(dialog).getByText(/入力した内容は残っています。/)).toBeTruthy()
    // 同じ内容をもう一度送らない（実行のボタンは押せない）
    expect((within(dialog).getByRole('button', { name: '対応済みにする' }) as HTMLButtonElement).disabled).toBe(true)
    expect(calls.filter((c) => c.method === 'POST').length).toBe(1)
    // 窓の後ろの詳細と指示の並びを読み直した（状態が「対応済み」になる）
    await waitFor(() => expect(calls.filter((c) => c.method === 'GET' && isDetail(c.url)).length).toBe(2))
    expect(onChanged).toHaveBeenCalled()
    expect(screen.getAllByText('対応済み').length).toBeGreaterThan(0)

    // ［最新の内容を読み直す］：もう対応済みにできないので、窓を閉じて、知らせを画面に残す
    fireEvent.click(within(dialog).getByRole('button', { name: '最新の内容を読み直す' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(screen.getByText(/架空 花子が先に対応済みにしました/)).toBeTruthy()
    expect(screen.queryByRole('button', { name: '対応済みにする' })).toBeNull()
  })

  it('訂正が届いた（409 lab-report-changed-since-view）ときは、読み直した後も操作ができるので、窓を残して読み直した値で確かめ直させる', async () => {
    let detail = followUp({
      correctionMark: { correctionId: 'c-2', importedAt: '2026-12-17T00:12:00Z', changedItemNames: ['HbA1c'] },
      correctionValues: { items: [{ itemName: 'HbA1c', beforeValue: '7.43', afterValue: '9.37', unit: '%', resultId: 'res-hba1c-v2' }], currentResultIds: ['res-fbs-v1', 'res-hba1c-v2'] },
    })
    const calls = serve((url, method) => {
      if (method === 'GET' && isDetail(url)) return json(detail)
      if (method === 'POST' && url === '/api/lab-followups/f-1/correction-acks') {
        const ids = (calls.at(-1)?.body?.resultIds as string[]) ?? []
        if (ids.includes('res-hba1c-v3')) return json({ followUpId: 'f-1', correctionId: 'c-3' }, 201)
        detail = followUp({
          correctionMark: { correctionId: 'c-3', importedAt: '2026-12-17T01:30:00Z', changedItemNames: ['HbA1c'] },
          correctionValues: { items: [{ itemName: 'HbA1c', beforeValue: '7.43', afterValue: '9.51', unit: '%', resultId: 'res-hba1c-v3' }], currentResultIds: ['res-fbs-v1', 'res-hba1c-v3'] },
        })
        return json({ type: 'urn:zero:problem:lab-report-changed-since-view', status: 409 }, 409)
      }
      return undefined
    })
    render(<LabFollowUpDetail patient={p1} session={nurse} followUpId="f-1" />)
    fireEvent.click(await screen.findByRole('button', { name: '訂正後の値を見たと記録する' }))
    const dialog = await screen.findByRole('dialog')
    fireEvent.click(within(dialog).getByRole('button', { name: '訂正後の値を見たと記録する' }))
    expect(await within(dialog).findByText(/表示した後に、この結果が変わりました。記録していません。/)).toBeTruthy()
    // 窓の中身は読み直した値になる
    expect(await within(dialog).findByText(/9\.51/)).toBeTruthy()
    fireEvent.click(within(dialog).getByRole('button', { name: '最新の内容を読み直す' }))
    await waitFor(() => expect(within(dialog).queryByRole('button', { name: '最新の内容を読み直す' })).toBeNull())
    expect(screen.getByRole('dialog')).toBeTruthy()
    // 確かめ直して送ると、読み直した今の値の ID を送る
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: '訂正後の値を見たと記録する' }))
    await waitFor(() => expect(calls.filter((c) => c.method === 'POST').length).toBe(2))
    expect([...((calls.filter((c) => c.method === 'POST')[1]!.body?.resultIds as string[] | undefined) ?? [])].sort()).toEqual(['res-fbs-v1', 'res-hba1c-v3'])
  })
})

describe('窓の対象の患者の枠（PR #940 のコード M3。UI-5-1）', () => {
  it('対応済みにする窓の患者の枠に、氏名・カナ・患者ID・生年月日と年齢・性別・同じ読みの印が出る', async () => {
    serve((url, method) => (method === 'GET' && isDetail(url) ? json(followUp()) : undefined))
    render(<LabFollowUpDetail patient={p1} session={nurse} followUpId="f-1" />)
    fireEvent.click(await screen.findByRole('button', { name: '対応済みにする' }))
    const dialog = await screen.findByRole('dialog')
    const box = dialog.querySelector('[data-part="dialog-patient"]') as HTMLElement
    const text = box.textContent ?? ''
    expect(text).toContain('架空　夏男')
    expect(text).toContain('（カクウ　ナツオ）')
    expect(text).toContain('0000215')
    expect(text).toContain('1961/07/02（満65歳）')
    expect(within(box).getByText('男')).toBeTruthy()
    expect(within(box).getByText('同じ読みの患者あり')).toBeTruthy()
  })
})

describe('誤記の印を付ける（PR #940 の臨床安全 S2。HZ-571。6.5・13.8）', () => {
  it('対応済みの記録に［誤記の印を付ける］があり、理由が空の間は押せず、入れると retraction を開いている患者で送る', async () => {
    const body = followUp({
      state: 'completed',
      completion: { occurredAt: '2026-12-17T04:20:00Z', method: 'phone' },
      actions: [{ actionId: 'a-7', entryKind: 'completion', occurredAt: '2026-12-17T04:20:00Z', method: 'phone', recordedBy: { staffId: 's-1', displayName: '架空 看子' }, recordedAt: '2026-12-17T04:20:30Z' }],
    })
    const calls = serve((url, method) => {
      if (method === 'GET' && isDetail(url)) return json(body)
      if (method === 'POST' && url === '/api/lab-followups/f-1/actions') return json({ actionId: 'a-8', followUpId: 'f-1', state: 'pending', attemptCount: 0 }, 201)
      return undefined
    })
    render(<LabFollowUpDetail patient={p1} session={nurse} followUpId="f-1" />)
    fireEvent.click(await screen.findByRole('button', { name: '誤記の印を付ける' }))
    const dialog = await screen.findByRole('dialog')
    expect(within(dialog).getByText(/指示は開いた状態（対応待ち）に戻ります/)).toBeTruthy()
    const action = within(dialog).getByRole('button', { name: '誤記の印を付ける' }) as HTMLButtonElement
    expect(action.disabled).toBe(true)
    expect(within(dialog).getByText('理由を入れてください。')).toBeTruthy()
    // 最初のフォーカスは［やめる］（UI-5-4）
    expect(document.activeElement).toBe(within(dialog).getByRole('button', { name: 'やめる' }))
    fireEvent.change(within(dialog).getByLabelText(/誤記の理由/), { target: { value: '別の患者の電話の記録だった' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '誤記の印を付ける' }))
    await waitFor(() => expect(calls.some((c) => c.method === 'POST')).toBe(true))
    const post = calls.find((c) => c.method === 'POST')!
    expect(post.body).toMatchObject({ patientId: 'p-1', entryKind: 'retraction', retractsActionId: 'a-7', note: '別の患者の電話の記録だった' })
  })

  it('誤記の印の付いた記録と、受診時に説明の完了（医師でない職員）には［誤記の印を付ける］を出さない', async () => {
    serve((url, method) =>
      method === 'GET' && isDetail(url)
        ? json(
            followUp({
              actions: [
                { actionId: 'a-1', entryKind: 'attempt', occurredAt: '2026-12-17T01:00:00Z', method: 'phone', result: 'reached', recordedBy: null, retraction: { note: '誤り', recordedBy: null, recordedAt: '2026-12-17T01:10:00Z' } },
                { actionId: 'a-2', entryKind: 'completion', occurredAt: '2026-12-17T02:00:00Z', method: 'explained_at_visit', recordedBy: null },
              ],
            }),
          )
        : undefined,
    )
    render(<LabFollowUpDetail patient={p1} session={nurse} followUpId="f-1" />)
    expect(await screen.findByText(/誤記の印：誤り/)).toBeTruthy()
    expect(screen.queryByRole('button', { name: '誤記の印を付ける' })).toBeNull()
  })
})

describe('UI-7-6・FS-7 操作の後のフォーカス（PR #1090 の画面 U2）：押したボタンが残っていればそこへ戻し、ページの外（body）に落とさない', () => {
  const blocked = { rejectionId: 'x-1', reason: 'identity-changed', identitySuspect: true, acknowledged: false, latestRejectedAt: '2026-12-17T00:12:00Z', count: 1 }
  /** 送信の答えを順に返す。'cut' は通信が切れた。 */
  const show = async (body: FollowUp, answers: (Response | 'cut')[]) => {
    const calls = serve((url, method) => {
      if (method === 'GET' && isDetail(url)) return json(body)
      const next = answers.shift()
      if (next === 'cut') throw new TypeError('network')
      return next
    })
    render(<LabFollowUpDetail patient={p1} session={nurse} followUpId="f-1" onBackToList={() => undefined} />)
    await screen.findByRole('button', { name: '対応待ちの一覧に戻る' })
    // 戻るボタンは読み込みの間も出ているので、読み込みが終わったことを待つ（混んだ CI で、欄が出る前に押しにいって落ちた）
    await waitFor(() => expect(screen.queryByText('結果への対応を読み込んでいます…')).toBeNull())
    return calls
  }
  // jsdom は押せなくなったボタンにフォーカスを残すので、本物のブラウザと同じ「外れた後」（body）から始める（fireEvent.click はフォーカスを移さない）
  const pressAttempt = () => {
    expect(document.activeElement).toBe(document.body)
    fireEvent.change(screen.getByLabelText('結果'), { target: { value: 'not_reached' } })
    fireEvent.click(screen.getByRole('button', { name: '連絡の試みを記録する' }))
  }

  it('連絡の試み：通信が切れたら［連絡の試みを記録する］に戻る。送り直して記録できた後も同じ', async () => {
    const calls = await show(followUp(), ['cut', json({ actionId: 'a-1', followUpId: 'f-1', state: 'unreached', attemptCount: 1 }, 201)])
    pressAttempt()
    expect(await screen.findByText(/記録できたか分かりません/)).toBeTruthy()
    const button = screen.getByRole('button', { name: '連絡の試みを記録する' })
    await waitFor(() => expect(document.activeElement).toBe(button))
    button.blur()
    fireEvent.click(button)
    expect(await screen.findByText(/^記録しました/)).toBeTruthy()
    await waitFor(() => expect(document.activeElement).toBe(button))
    expect(calls.filter((c) => c.method === 'POST').map((c) => c.body?.requestId)).toHaveLength(2)
  })

  it('連絡の試み：今より後の日時で断られたら（400）、［連絡の試みを記録する］に戻る', async () => {
    await show(followUp(), [json({ type: 'urn:zero:problem:occurred-in-future', status: 400 }, 400)])
    pressAttempt()
    expect(await screen.findByText(/今より後になっています/)).toBeTruthy()
    await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('button', { name: '連絡の試みを記録する' })))
  })

  it('取り込めていない訂正の［見たと記録する］：通信が切れたらそのボタンに戻る', async () => {
    await show(followUp({ blockedCorrection: blocked }), ['cut'])
    fireEvent.click(screen.getByRole('button', { name: '見たと記録する' }))
    expect(await screen.findByText(/記録できたか分かりません/)).toBeTruthy()
    await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('button', { name: '見たと記録する' })))
  })

  describe('記録の後の読み直しが、次に押した［見たと記録する］より遅れて終わる（PR #1090 の画面 U5）', () => {
    const deferred = () => {
      let resolve!: (r: Response) => void
      let reject!: (e: Error) => void
      const promise = new Promise<Response>((ok, ng) => {
        resolve = ok
        reject = ng
      })
      return { promise, resolve, reject }
    }
    /** 連絡の試みを記録し、その後の読み直しと、続けて押した［見たと記録する］の答えを止めたところまで進める。答えは試験が決めた順に届かせる。 */
    const holdBoth = async () => {
      const body = followUp({ blockedCorrection: blocked })
      const reread = deferred()
      const ack = deferred()
      let reads = 0
      vi.stubGlobal(
        'fetch',
        vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
          const url = String(input)
          if ((init?.method ?? 'GET') === 'GET') return ++reads === 1 ? Promise.resolve(json(body)) : reread.promise
          return url.endsWith('/actions') ? Promise.resolve(json({ actionId: 'a-1', followUpId: 'f-1', state: 'unreached', attemptCount: 1 }, 201)) : ack.promise
        }),
      )
      render(<LabFollowUpDetail patient={p1} session={nurse} followUpId="f-1" onBackToList={() => undefined} />)
      await screen.findByRole('button', { name: '対応待ちの一覧に戻る' })
      await waitFor(() => expect(screen.queryByText('結果への対応を読み込んでいます…')).toBeNull())
      pressAttempt()
      const attempt = screen.getByRole('button', { name: /連絡の試みを記録する|記録しています/ })
      expect(await screen.findByText(/^記録しました/)).toBeTruthy()
      await waitFor(() => expect(document.activeElement).toBe(attempt))
      const seen = screen.getByRole('button', { name: '見たと記録する' }) as HTMLButtonElement
      fireEvent.click(seen)
      await waitFor(() => expect(seen.disabled).toBe(true))
      // 本物のブラウザでは、送信中に押せなくなった［見たと記録する］からフォーカスが外れる
      attempt.blur()
      expect(document.activeElement).toBe(document.body)
      return {
        seen,
        rereadArrives: async (over: FollowUp = {}) => {
          reread.resolve(json({ ...body, state: 'unreached', attemptCount: 1, ...over }))
          await waitFor(() => expect(screen.queryByText('連絡がつかず残す')).toBeTruthy())
          await settle()
        },
        ackCut: async () => {
          ack.reject(new TypeError('network'))
          expect(await screen.findByText(/記録できたか分かりません/)).toBeTruthy()
        },
      }
    }

    it('読み直し → 通信切れの順：読み直しは［連絡の試みを記録する］にフォーカスを移さず、通信切れの後は［見たと記録する］にある', async () => {
      const { seen, rereadArrives, ackCut } = await holdBoth()
      await rereadArrives()
      expect(document.activeElement, '送信中に、前に押したボタンへフォーカスを移した').toBe(document.body)
      await ackCut()
      await waitFor(() => expect(document.activeElement).toBe(seen))
    })

    it('通信切れ → 読み直しの順：［見たと記録する］に置いたまま動かさない', async () => {
      const { seen, rereadArrives, ackCut } = await holdBoth()
      await ackCut()
      await waitFor(() => expect(document.activeElement).toBe(seen))
      await rereadArrives()
      expect(document.activeElement).toBe(seen)
    })

    it('読み直しで［見たと記録する］が消えたら（別の職員が先に記録した）、ページの外に落とさず［対応待ちの一覧に戻る］へ移る', async () => {
      const { rereadArrives } = await holdBoth()
      await rereadArrives({ blockedCorrection: { ...blocked, acknowledged: true } })
      expect(screen.queryByRole('button', { name: /見たと記録する|記録しています/ })).toBeNull()
      await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('button', { name: '対応待ちの一覧に戻る' })))
    })
  })

  it('先に閉じられて断られ（409）、書式ごとボタンが消えたら、［対応待ちの一覧に戻る］へ移る', async () => {
    const body = followUp()
    await show(body, [json({ type: 'urn:zero:problem:lab-followup-withdrawn', status: 409 }, 409)])
    body.state = 'withdrawn'
    pressAttempt()
    await waitFor(() => expect(screen.queryByRole('button', { name: '連絡の試みを記録する' })).toBeNull())
    await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('button', { name: '対応待ちの一覧に戻る' })))
  })

  it('誤記の印を付けて、押した［誤記の印を付ける］が消えたら、［対応待ちの一覧に戻る］へ移る', async () => {
    const attempt = { actionId: 'a-1', entryKind: 'attempt', occurredAt: '2026-12-17T01:00:00Z', method: 'phone', result: 'not_reached', recordedBy: null, recordedAt: '2026-12-17T01:01:00Z' }
    const body = followUp({ actions: [attempt] })
    await show(body, [json({ actionId: 'a-2', followUpId: 'f-1', state: 'pending', attemptCount: 0 }, 201)])
    fireEvent.click(screen.getByRole('button', { name: '誤記の印を付ける' }))
    const dialog = await screen.findByRole('dialog')
    fireEvent.change(within(dialog).getByLabelText(/誤記の理由/), { target: { value: '架空の理由' } })
    body.actions = [{ ...attempt, retraction: { note: '架空の理由', recordedBy: null, recordedAt: '2026-12-17T01:10:00Z' } }]
    fireEvent.click(within(dialog).getByRole('button', { name: '誤記の印を付ける' }))
    await waitFor(() => expect(screen.queryByRole('button', { name: '誤記の印を付ける' })).toBeNull())
    await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('button', { name: '対応待ちの一覧に戻る' })))
  })
})

describe('#777：連絡の試みの日付と時刻は文字の欄（UW-4-7）', () => {
  const show = async () => {
    const calls = serve((url, method) => {
      if (method === 'GET' && isDetail(url)) return json(followUp())
      return json({ actionId: 'a-1', followUpId: 'f-1', state: 'unreached', attemptCount: 1 }, 201)
    })
    render(<LabFollowUpDetail patient={p1} session={nurse} followUpId="f-1" onBackToList={() => undefined} />)
    const day = await screen.findByLabelText<HTMLInputElement>('連絡した日')
    const time = screen.getByLabelText<HTMLInputElement>('時刻')
    fireEvent.change(screen.getByLabelText('結果'), { target: { value: 'not_reached' } })
    const press = () => fireEvent.click(screen.getByRole('button', { name: '連絡の試みを記録する' }))
    return { calls, day, time, press, sent: () => calls.filter((c) => c.method === 'POST') }
  }

  it.each([
    ['20261216', '00:00', '2026-12-16T00:00:00+09:00'],
    ['２０２６／１２／１６', '2359', '2026-12-16T23:59:00+09:00'],
  ])('%s と %s を、日本時間の時点にして送る', async (typedDay, typedTime, expected) => {
    const { day, time, press, sent } = await show()
    expect(day.type).toBe('text')
    fireEvent.change(day, { target: { value: typedDay } })
    fireEvent.change(time, { target: { value: typedTime } })
    press()
    await waitFor(() => expect(sent()).toHaveLength(1))
    expect(sent()[0]!.body?.occurredAt).toBe(expected)
  })

  it('読めない日付のまま押すと送らず、欄の下に直し方が出て日付の欄へ移る', async () => {
    const { day, press, sent } = await show()
    fireEvent.change(day, { target: { value: '12/16' } })
    press()
    expect(screen.getByText('連絡した日は 2026/12/15 の形で入れてください。')).toBeTruthy()
    expect(document.activeElement).toBe(day)
    expect(sent()).toHaveLength(0)
  })
})
