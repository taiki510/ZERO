// #89 の画面の試験のうち、受入テスト（Workspace.issue89.test.tsx）が実装に残したもの（docs/specs/patient-background.md 8.1・10.5・13.3節）：
// R4（60秒ごと・openToken の見出し）、20秒の時間切れ、要求を重ねない、3分で前の内容を出さない、refresh-not-opened の後に人の口で読み直す、
// 帯の文（見える範囲が一部の職種）、相手の印（present・not_present・unreadable、応答全体の失敗）。
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react'
import { useEffect } from 'react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { parsePatientId } from '../patientId'
import { parseAllergies, parseMedical, type Allergies, type ReadKind } from './api'
import { AllergyBanner } from './AllergyBanner'
import { summaryText } from './text'
import { readTimeoutMs, refreshIntervalMs, resumeMinimumMs, staleAfterMs, useBackgroundRead, type OpenRound } from './useBackgroundRead'

const staff = { staffId: 's-1', displayName: '架空 医師' }
const pid = parsePatientId('p-1')!

function body(over: Partial<Record<string, unknown>> = {}) {
  return {
    patientId: 'p-1',
    readAt: '2026-12-07T01:00:00Z',
    visibleCategories: ['drug', 'food', 'other'],
    hiddenCategories: [],
    summary: { overall: 'present', presentCategories: ['drug'], unconfirmedCategories: ['food', 'other'], noneConfirmedCategories: [], oldestConfirmedOn: null },
    categories: [
      { category: 'drug', status: 'present', stateEventId: 'e-1', stateVersion: 1, noneConfirmation: null, entries: [{ entryId: 'a-1', versionId: 'v-1', version: 1, cause: '架空薬A', symptom: null, createdAt: '2026-12-01T00:00:00Z', createdBy: staff, recordedAt: '2026-12-01T00:00:00Z', recordedBy: staff }] },
      { category: 'food', status: 'unconfirmed', stateEventId: null, stateVersion: 0, noneConfirmation: null, entries: [] },
      { category: 'other', status: 'unconfirmed', stateEventId: null, stateVersion: 0, noneConfirmation: null, entries: [] },
    ],
    linkedPatients: [],
    history: null,
    openToken: 'token-1',
    ...over,
  }
}

const json = (b: unknown, status = 200) => new Response(JSON.stringify(b), { status, headers: { 'Content-Type': 'application/json' } })

function Harness({ open }: { open: OpenRound | null }) {
  const r = useBackgroundRead(open, 'allergies', true, parseAllergies, (a) => JSON.stringify(a.summary), () => undefined)
  const v = r.view
  return (
    <p data-testid="out">
      {v.phase === 'ok' ? `ok:${summaryText(v.data)}` : v.phase}
      {r.changedAt !== null ? '｜変わりました' : ''}
    </p>
  )
}

/** 患者を開くと同時に画面も変わる Workspace と同じく、開いた回の最初の描画の後に R2 を頼む。ボタンで後から R2 も頼める。 */
function SwitchingHarness({ open }: { open: OpenRound | null }) {
  const r = useBackgroundRead(open, 'allergies', true, parseAllergies, (a) => JSON.stringify(a.summary), () => undefined)
  const { reread } = r
  useEffect(() => {
    reread('R2')
  }, [reread])
  return (
    <>
      <p data-testid="out">{r.view.phase === 'ok' ? `ok:${summaryText(r.view.data)}` : r.view.phase}</p>
      <button type="button" onClick={() => reread('R2')}>切り替え</button>
    </>
  )
}

type Call = { url: string; headers: Record<string, string>; signal: AbortSignal | undefined }

describe('#89 開いたままの画面の読み直し（8.1節）', () => {
  let calls: Call[]
  let respond: (url: string) => Promise<Response> | Response

  beforeEach(() => {
    vi.useFakeTimers()
    calls = []
    respond = () => json(body())
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input)
        const signal = init?.signal ?? undefined
        calls.push({ url, headers: (init?.headers ?? {}) as Record<string, string>, signal })
        return new Promise<Response>((resolve, reject) => {
          signal?.addEventListener('abort', () => reject(new DOMException('aborted', 'AbortError')))
          void Promise.resolve(respond(url)).then(resolve, reject)
        })
      }),
    )
  })

  afterEach(() => {
    cleanup()
    vi.useRealTimers()
    vi.unstubAllGlobals()
  })

  const out = () => screen.getByTestId('out').textContent ?? ''
  const flush = () => act(async () => {
    await vi.advanceTimersByTimeAsync(0)
  })

  it('HZ408_R4：60秒ごとに refresh の口を、人の口の openToken を見出しに付けて呼ぶ（URL に入れない）', async () => {
    render(<Harness open={{ patientId: pid, accessReason: null, token: 1 }} />)
    await flush()
    expect(out()).toContain('ok:アレルギー：あり（薬）')
    expect(calls).toHaveLength(1)
    expect(calls[0].url).toBe('/api/patients/p-1/allergies')

    await act(async () => {
      await vi.advanceTimersByTimeAsync(refreshIntervalMs)
    })
    expect(calls).toHaveLength(2)
    expect(calls[1].url).toBe('/api/patients/p-1/allergies/refresh')
    expect(calls[1].headers['X-Zero-Open-Token']).toBe('token-1')
    expect(calls[1].url).not.toContain('token-1')
  })

  it('HZ408_refresh_that_does_not_return_within_timeout_shows_unreadable：20秒で取り消し「読み込めなかった」にし、前のまとめを出さない。次の R4 は重ねない', async () => {
    render(<Harness open={{ patientId: pid, accessReason: null, token: 1 }} />)
    await flush()
    respond = () => new Promise<Response>(() => undefined) // 返らない
    await act(async () => {
      await vi.advanceTimersByTimeAsync(refreshIntervalMs)
    })
    expect(out()).toContain('ok:') // 待つ間は前の内容を出したまま（点滅させない）
    await act(async () => {
      await vi.advanceTimersByTimeAsync(readTimeoutMs)
    })
    expect(out()).toBe('failed')
    expect(calls[1].signal?.aborted).toBe(true)
  })

  it('患者を開くと同時の画面の切り替え（R2）は、返っていない R1 を取り消さず、同じ口を2回読まない。R1 の後の R2 は読む', async () => {
    let release: (r: Response) => void = () => undefined
    respond = () => new Promise<Response>((r) => (release = r))
    render(<SwitchingHarness open={{ patientId: pid, accessReason: null, token: 1 }} />)
    await flush()
    expect(calls).toHaveLength(1)
    expect(calls[0].signal?.aborted).toBe(false)
    expect(out()).toBe('loading')
    await act(async () => release(json(body())))
    await flush()
    expect(out()).toContain('ok:アレルギー：あり（薬）')

    respond = () => json(body())
    fireEvent.click(screen.getByRole('button', { name: '切り替え' }))
    await flush()
    expect(calls).toHaveLength(2)
    expect(calls[1].url).toBe('/api/patients/p-1/allergies')
  })

  it('要求が返る前の次の R4 は送らない（同じ口の要求を重ねない）', async () => {
    render(<Harness open={{ patientId: pid, accessReason: null, token: 1 }} />)
    await flush()
    let release: (r: Response) => void = () => undefined
    respond = () => new Promise<Response>((r) => (release = r))
    await act(async () => {
      await vi.advanceTimersByTimeAsync(refreshIntervalMs)
    })
    expect(calls).toHaveLength(2)
    // 時間切れの手前（19秒）まで次の R4 は来ない。間隔を短くした場合も重ならないことは inFlight で守る
    await act(async () => {
      await vi.advanceTimersByTimeAsync(readTimeoutMs - 1000)
    })
    expect(calls).toHaveLength(2)
    await act(async () => release(json(body())))
  })

  it('HZ408_banner_hides_summary_when_not_read_for_three_minutes：3分読めないと前の内容を出さず「読み直せていません」にし、すぐ読み直す', async () => {
    render(<Harness open={{ patientId: pid, accessReason: null, token: 1 }} />)
    await flush()
    respond = () => new Promise<Response>(() => undefined) // 以後は返らない（休止から戻った端末の模擬として、時計だけ進める）
    vi.setSystemTime(Date.now() + staleAfterMs + 1000)
    await act(async () => {
      await vi.advanceTimersByTimeAsync(10_000)
    })
    expect(out()).toBe('stale')
    // すぐ読み直す。refresh の口で送る（無操作の時刻を進めない。PR #405 の臨床安全のレビューの推奨1）
    expect(calls.at(-1)?.url).toBe('/api/patients/p-1/allergies/refresh')
    expect(calls.at(-1)?.headers['X-Zero-Open-Token']).toBe('token-1')
  })

  it('HZ408_refresh_forbidden_rereads_with_human_endpoint：refresh-not-opened を受けたら人の口で読み直す', async () => {
    render(<Harness open={{ patientId: pid, accessReason: null, token: 1 }} />)
    await flush()
    respond = (url) => (url.endsWith('/refresh') ? json({ type: 'urn:zero:problem:refresh-not-opened', status: 403 }, 403) : json(body({ openToken: 'token-2' })))
    await act(async () => {
      await vi.advanceTimersByTimeAsync(refreshIntervalMs)
    })
    for (let i = 0; i < 5; i++) await flush() // 403 の応答を読み終え、人の口で読み直す（次の順番で送る）
    expect(calls.map((c) => c.url)).toEqual(['/api/patients/p-1/allergies', '/api/patients/p-1/allergies/refresh', '/api/patients/p-1/allergies'])
    expect(out()).toContain('ok:')
  })

  it('R4 で前と変わったら「変わりました」を出す（自分の書き込みの後の R3 では出さない。13.3節）', async () => {
    render(<Harness open={{ patientId: pid, accessReason: null, token: 1 }} />)
    await flush()
    respond = () => json(body({ summary: { overall: 'unconfirmed', presentCategories: [], unconfirmedCategories: ['drug', 'food', 'other'], noneConfirmedCategories: [], oldestConfirmedOn: null } }))
    await act(async () => {
      await vi.advanceTimersByTimeAsync(refreshIntervalMs)
    })
    expect(out()).toContain('変わりました')
  })
})

/** 既往歴・他院の処方薬の応答（7.2節）。'none' は両方「なし（確認済み）」、'present' は他院の処方薬に服用中の件がある。 */
function medicalBody(patientId: string, state: 'none' | 'present', openToken = 'mtoken-1') {
  const none = { stateEventId: 'm-1', confirmedAt: '2026-11-02T01:00:00Z', confirmedOn: '2026-11-02', confirmedBy: staff, source: 'self_report', lastCheckedOn: null }
  const entry = {
    entryId: 'o-1', versionId: 'ov-1', version: 1, conditionName: null, period: null, note: null, drugName: '架空薬D', dosage: null, prescriber: { kind: 'otc_supplement', name: null },
    source: 'self_report', endedPeriod: null, lastCheckedOn: null, discontinuedOn: null, discontinuedBy: null, recordedAt: '2026-12-01T00:00:00Z', recordedBy: staff,
  }
  return {
    patientId,
    medicalHistory: state === 'none' ? { status: 'none_confirmed', stateEventId: 'm-1', noneConfirmation: none, entries: [] } : { status: 'unconfirmed', stateEventId: null, noneConfirmation: null, entries: [] },
    outsideMedications:
      state === 'none'
        ? { status: 'none_confirmed', stateEventId: 'm-2', noneConfirmation: none, activeEntries: [], discontinuedEntries: [] }
        : { status: 'active_present', stateEventId: 'm-3', noneConfirmation: null, activeEntries: [entry], discontinuedEntries: [] },
    history: null,
    openToken,
  }
}

/** 読む口の種類ごとに、表示の要約（ok:<内容> か段階）を出す。 */
function KindHarness({ open, kind }: { open: OpenRound | null; kind: ReadKind }) {
  const r = useBackgroundRead<{ patientId: ReturnType<typeof parsePatientId> & string; openToken: string | null; text: string }>(
    open,
    kind,
    true,
    (v) => {
      if (kind === 'allergies') {
        const a = parseAllergies(v)
        return { patientId: a.patientId, openToken: a.openToken, text: summaryText(a) }
      }
      const m = parseMedical(v)
      return { patientId: m.patientId, openToken: m.openToken, text: `${m.medicalHistory.status}/${m.outsideMedications.status}` }
    },
    (d) => d.text,
    () => undefined,
  )
  return (
    <>
      <p data-testid="out">{r.view.phase === 'ok' ? `ok:${r.view.data.patientId}:${r.view.data.text}` : r.view.phase}</p>
      <button type="button" onClick={() => r.reread('retry')}>
        読み直す
      </button>
    </>
  )
}

const pidB = parsePatientId('p-2')!
const roundA: OpenRound = { patientId: pid, accessReason: null, token: 1 }
const roundB: OpenRound = { patientId: pidB, accessReason: null, token: 2 }

describe('#89 遅れて届いた refresh の応答を捨てる（HZ-006・HZ-007。10.5節の表）', () => {
  let calls: Call[]
  let respond: (url: string) => Promise<Response> | Response

  beforeEach(() => {
    vi.useFakeTimers()
    calls = []
    respond = () => json(body())
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input)
        const signal = init?.signal ?? undefined
        calls.push({ url, headers: (init?.headers ?? {}) as Record<string, string>, signal })
        // 取り消しを無視して応答を届ける（応答が既に送られていた・取り消しが間に合わなかった場合を模す。届いた応答を捨てるのは画面の照らしの役目）
        return Promise.resolve(respond(url))
      }),
    )
  })

  afterEach(() => {
    cleanup()
    vi.useRealTimers()
    vi.unstubAllGlobals()
  })

  const out = () => screen.getByTestId('out').textContent ?? ''
  const flush = () => act(async () => {
    await vi.advanceTimersByTimeAsync(0)
  })
  /** 患者A（なし）・患者B（あり）の応答。 */
  const bodyOf = (kind: ReadKind, patient: 'p-1' | 'p-2') =>
    kind === 'allergies'
      ? patient === 'p-1'
        ? body({ patientId: 'p-1', summary: { overall: 'none_confirmed', presentCategories: [], unconfirmedCategories: [], noneConfirmedCategories: ['drug', 'food', 'other'], oldestConfirmedOn: '2026-11-02' } })
        : body({ patientId: 'p-2' })
      : medicalBody(patient, patient === 'p-1' ? 'none' : 'present')

  const cases = (['allergies', 'medical-background'] as const).flatMap((kind) =>
    (['R4', 'R5'] as const).flatMap((trigger) => (['ok', 'failed'] as const).map((outcome) => ({ kind, trigger, outcome }))),
  )

  it.each(cases)(
    'HZ007_late_refresh_response_of_previous_patient_is_discarded($trigger, $outcome)：$kind の口で、Aの refresh の応答が Bを開いた後に届いても、Bの表示を変えない',
    async ({ kind, trigger, outcome }) => {
      respond = (url) => json(bodyOf(kind, url.includes('/p-2/') ? 'p-2' : 'p-1'))
      const view = render(<KindHarness open={roundA} kind={kind} />)
      await flush()
      expect(out()).toMatch(/^ok:p-1:/)

      // Aの refresh を止める
      let releaseA: (r: Response) => void = () => undefined
      respond = (url) => (url.includes('/p-1/') ? new Promise<Response>((r) => (releaseA = r)) : json(bodyOf(kind, 'p-2')))
      const sent = calls.length
      if (trigger === 'R4') {
        await act(async () => {
          await vi.advanceTimersByTimeAsync(refreshIntervalMs)
        })
      } else {
        await act(async () => {
          await vi.advanceTimersByTimeAsync(resumeMinimumMs + 1000)
          window.dispatchEvent(new Event('focus'))
        })
      }
      expect(calls).toHaveLength(sent + 1)
      expect(calls.at(-1)?.url).toBe(`/api/patients/p-1/${kind}/refresh`)

      // Bを開く（開いた回が変わる）
      view.rerender(<KindHarness open={roundB} kind={kind} />)
      await flush()
      expect(out()).toMatch(/^ok:p-2:/)
      const before = out()

      await act(async () => releaseA(outcome === 'ok' ? json(bodyOf(kind, 'p-1')) : json({ type: 'urn:zero:problem:internal-error', status: 500 }, 500)))
      await flush()
      expect(out()).toBe(before) // Aの内容も、Aの失敗（読み込めなかった）も、Bに出ない
    },
  )

  it.each(['allergies', 'medical-background'] as const)(
    'HZ006_response_with_other_patient_id_in_same_open_session_shows_unreadable(refresh)：%s の refresh の応答の patientId が開いている患者と違えば、表示に使わず「読み込めなかった」にする',
    async (kind) => {
      respond = () => json(bodyOf(kind, 'p-1'))
      render(<KindHarness open={roundA} kind={kind} />)
      await flush()
      expect(out()).toMatch(/^ok:p-1:/)
      respond = (url) => json(bodyOf(kind, url.endsWith('/refresh') ? 'p-2' : 'p-1')) // 開いた回は同じ（A）なのに、Bの応答
      await act(async () => {
        await vi.advanceTimersByTimeAsync(refreshIntervalMs)
      })
      expect(calls.at(-1)?.url).toBe(`/api/patients/p-1/${kind}/refresh`)
      expect(out()).toBe('failed')
    },
  )

  it('HZ006_response_with_other_patient_id_in_same_open_session_shows_unreadable(7.2)：既往歴・他院の処方薬の人の口の応答の patientId が違えば「読み込めなかった」にする', async () => {
    respond = () => json(medicalBody('p-2', 'none'))
    render(<KindHarness open={roundA} kind="medical-background" />)
    await flush()
    expect(out()).toBe('failed')
  })
})

describe('#89 読み直しが続けて失敗しても人の口を繰り返し呼ばない（PR #405 の臨床安全のレビューの推奨1）', () => {
  let calls: Call[]
  let respond: (url: string) => Promise<Response> | Response

  beforeEach(() => {
    vi.useFakeTimers()
    calls = []
    respond = () => json(body())
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input)
        const signal = init?.signal ?? undefined
        calls.push({ url, headers: (init?.headers ?? {}) as Record<string, string>, signal })
        return new Promise<Response>((resolve, reject) => {
          signal?.addEventListener('abort', () => reject(new DOMException('aborted', 'AbortError')))
          void Promise.resolve(respond(url)).then(resolve, reject)
        })
      }),
    )
  })

  afterEach(() => {
    cleanup()
    vi.useRealTimers()
    vi.unstubAllGlobals()
  })

  const out = () => screen.getByTestId('out').textContent ?? ''
  const minutes = (n: number) =>
    act(async () => {
      await vi.advanceTimersByTimeAsync(n * 60_000)
    })

  it('最初の読みが失敗したら、印がないので自動の読み直し（R4・3分の確かめ）を送らない。［読み直す］で人の口を1回読む', async () => {
    respond = () => json({ type: 'urn:zero:problem:internal-error', status: 500 }, 500)
    render(<Harness open={{ patientId: pid, accessReason: null, token: 1 }} />)
    await minutes(10)
    expect(out()).toBe('failed')
    expect(calls.map((c) => c.url)).toEqual(['/api/patients/p-1/allergies'])
  })

  it('refresh-not-opened の後の人の口への切り替えは、開いた回ごとに1回だけ', async () => {
    respond = (url) => (url.endsWith('/refresh') ? json({ type: 'urn:zero:problem:refresh-not-opened', status: 403 }, 403) : json(body({ openToken: 'token-2' })))
    render(<Harness open={{ patientId: pid, accessReason: null, token: 1 }} />)
    await minutes(10)
    // R1 → refresh（403）→ 人の口（1回だけ）→ refresh（403）→ 印を捨てて「読み込めなかった」。その後は送らない
    expect(calls.map((c) => c.url)).toEqual(['/api/patients/p-1/allergies', '/api/patients/p-1/allergies/refresh', '/api/patients/p-1/allergies', '/api/patients/p-1/allergies/refresh'])
    expect(out()).toBe('failed')
  })

  it('3分を超えた後も、送っている読み直しを取り消して送り直さない（応答の遅いサーバーでも回復する）', async () => {
    render(<KindHarness open={roundA} kind="allergies" />)
    await act(async () => {
      await vi.advanceTimersByTimeAsync(0)
    })
    respond = () => new Promise<Response>((r) => window.setTimeout(() => r(json(body())), 15_000)) // 15秒で返す
    vi.setSystemTime(Date.now() + staleAfterMs + 1000)
    await act(async () => {
      await vi.advanceTimersByTimeAsync(10_000)
    })
    expect(out()).toBe('stale')
    const sent = calls.length
    await act(async () => {
      await vi.advanceTimersByTimeAsync(10_000) // 次の3分の確かめ（10秒ごと）でも取り消さない
    })
    expect(calls).toHaveLength(sent)
    expect(calls.at(-1)?.signal?.aborted).toBe(false)
    await act(async () => {
      await vi.advanceTimersByTimeAsync(5_000)
    })
    expect(out()).toMatch(/^ok:/)
  })
})

describe('#89 帯2の文と相手の印（13.3節）', () => {
  afterEach(cleanup)

  const parsed = (over: Partial<Record<string, unknown>>): Allergies => parseAllergies(body(over))

  it('REQ205_13：管理栄養士は「食物アレルギー：なし（確認済み …）／薬・その他：この職種では表示しない」で、「アレルギー：なし」と書かない', () => {
    const a = parsed({
      visibleCategories: ['food'],
      hiddenCategories: ['drug', 'other'],
      categories: [{ category: 'food', status: 'none_confirmed', stateEventId: 'e', stateVersion: 1, noneConfirmation: null, entries: [] }],
      summary: { overall: 'none_confirmed_in_visible_scope', presentCategories: [], unconfirmedCategories: [], noneConfirmedCategories: ['food'], oldestConfirmedOn: '2026-11-02' },
    })
    expect(summaryText(a)).toBe('食物アレルギー：なし（確認済み 2026/11/02）／薬・その他：この職種では表示しない')
  })

  it('REQ205_13：医事職員は「薬・その他のアレルギー：なし（確認済み。最も古い確認日 …）／食物：この職種では表示しない」', () => {
    const a = parsed({
      visibleCategories: ['drug', 'other'],
      hiddenCategories: ['food'],
      summary: { overall: 'none_confirmed_in_visible_scope', presentCategories: [], unconfirmedCategories: [], noneConfirmedCategories: ['drug', 'other'], oldestConfirmedOn: '2026-11-02' },
    })
    expect(summaryText(a)).toBe('薬・その他のアレルギー：なし（確認済み。最も古い確認日 2026/11/02）／食物：この職種では表示しない')
  })

  it('REQ205_7：unreadable の相手には「読み込めなかった」を出し、自分のまとめは出したまま。not_present の相手には何も出さない', () => {
    const a = parsed({
      linkedPatients: [
        { patientId: 'p-2', patientNumber: '5678', allergyInVisibleScope: 'unreadable' },
        { patientId: 'p-3', patientNumber: '9012', allergyInVisibleScope: 'not_present' },
      ],
    })
    render(<AllergyBanner view={{ phase: 'ok', data: a, readAt: Date.now() }} linkedFromDetail={[]} changedAt={null} onDismissChanged={() => undefined} onOpenSection={() => undefined} onReread={() => undefined} />)
    const text = document.body.textContent ?? ''
    expect(text).toContain('アレルギー：あり（薬）')
    expect(text).toContain('相手（患者ID 0005678）のアレルギーを読み込めなかった')
    expect(text).not.toContain('0009012')
  })

  it('REQ205_7：応答全体が読めないときは、詳細の印の相手ごとに「読み込めなかった」を出す', () => {
    render(
      <AllergyBanner
        view={{ phase: 'failed', lastReadAt: null }}
        linkedFromDetail={[{ patientId: parsePatientId('p-2')!, patientNumber: '5678' }]}
        changedAt={null}
        onDismissChanged={() => undefined}
        onOpenSection={() => undefined}
        onReread={() => undefined}
      />,
    )
    expect(screen.getByRole('alert').textContent).toContain('相手（患者ID 0005678）のアレルギーを読み込めなかった')
    expect(screen.getByRole('button', { name: '読み直す' })).toBeTruthy()
  })
})
