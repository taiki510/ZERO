// #1169（同じ検体かもしれない結果の取消を、対応の担当に見せる。リスクA。HZ-572）の受入テスト（画面）のうち、LF2 結果への対応の詳細。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。架空の患者・架空の検査だけを使う。
// 設計：#1169 の【画面の設計】3節（文は写したもの）と 7節の FS-9・FS-10・FS-11、docs/specs/lab-result-followups.md 6.6b・7.1・9節。
// 一覧（LF1）は lf1List.acceptance.test.tsx、診察画面・検査結果の画面は patientSide.acceptance.test.tsx、医師の知らせの窓は ../labResults/specimenDoubtNotice.acceptance.test.tsx。
//
// 推測した点（合わせ込みは、下の fixture と notice・reasons の関数だけで済むようにした）：
// J1 注意は、今のほかの知らせと同じ role="status" の1つの囲みに入る。文は、改行・太字・箇条書きの分け方を問わず、空白を除いた文字で照らす。
// J2 「知らせが出ていないとき」は details（閉じていても見出しが見える）。開いた後の文は指示が開いているかで変わる。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import type { PatientDetail } from '../patients/api'
import { LabFollowUpDetail } from './LabFollowUpDetail'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

type Json = Record<string, unknown>
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const squeeze = (t: string | null | undefined) => (t ?? '').replace(/\s+/g, '')
const page = () => squeeze(document.body.textContent)
const settle = (ms = 40) =>
  act(async () => {
    await new Promise((r) => setTimeout(r, ms))
  })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const nurse: Session = { userId: 'dev-nurse', displayName: '架空 看子', roles: ['nurse'], permissions: ['patient.basic.read', 'record_history.read', 'lab_result.respond'], idleTimeoutSeconds: 600, environment: null }
const clerk: Session = { ...nurse, userId: 'dev-clerk', displayName: '架空 花子', roles: ['clerk'], permissions: ['patient.basic.read', 'lab_result.respond'] }
const dietitian: Session = { ...nurse, userId: 'dev-dietitian', displayName: '架空 栄子', roles: ['dietitian'] }
const physician: Session = { ...nurse, userId: 'dev-doctor', displayName: '架空 二郎', roles: ['physician'], permissions: [...nurse.permissions, 'lab_result.confirm'] }

const p1 = {
  patientId: 'p-1', patientNumber: '0000215', name: '架空　夏男', nameKana: 'カクウ　ナツオ', birthDate: '1961-07-02', sex: 'male', age: 65, phone: '03-0000-7711', hasSameKana: true, hasActiveIdentityLink: false,
} as unknown as PatientDetail

const doubt = (confirmedByPhysician: boolean): Json => ({ specimenDoubt: { confirmedByPhysician } })

/** 7.4 の応答（LabResultsEndpoints.FollowUpReads.cs の項目に、6.6b の specimenDoubt を足した形）。 */
function followUp(...over: Json[]): Json {
  return Object.assign(
    {
      patientId: 'p-1', followUpId: 'f-1', reportId: 'r-x', linkNo: 1, reviewId: 'rv-1', kindId: 'k-phone', code: 'phone', name: '電話で連絡', handling: 'contact', assigneeRole: 'nurse',
      memo: '架空のメモ：受診を勧める', instructedBy: { staffId: 'd-1', displayName: '架空 一郎' }, instructedAt: '2026-12-16T01:05:00Z', collectedOn: '2026-12-14', sourceName: '架空検査センター', itemNames: 'HbA1c',
      state: 'pending', attemptCount: 0, lastAttempt: null, completion: null, withdrawal: null, linkUnlinked: null, correctionMark: null, blockedCorrection: null, specimenDoubt: null,
      reportReviewState: 'reviewed', contactedPatient: null, unlinkAcked: null, toldPatient: false, toldAt: null, toldMethod: null, correctionValuesWithheld: false, correctionValues: null, actions: [],
    },
    ...over,
  ) as Json
}

const told: Json = { toldPatient: true, toldAt: '2026-12-16T02:20:00Z', toldMethod: 'phone' } // 日本時間 12/16 11:20
const openTold: Json = { ...told, attemptCount: 1 } // つながっただけで、まだ対応済みにしていない
const completed: Json = { ...told, state: 'completed', completion: { occurredAt: '2026-12-16T02:20:00Z', method: 'phone' } }
const withdrawn: Json = { state: 'withdrawn', withdrawal: { withdrawnAt: '2026-12-17T02:00:00Z', withdrawnBy: { staffId: 'd-1', displayName: '架空 一郎' }, reason: '架空の理由' } }
const suspect: Json = { blockedCorrection: { latestRejectedAt: '2026-12-17T02:00:00Z', reason: 'identity-changed', count: 1, rejectionId: 'rej-1', identitySuspect: true, acknowledged: false } }
const blocked: Json = { blockedCorrection: { ...(suspect.blockedCorrection as Json), reason: 'item-missing', identitySuspect: false } }
const corrected: Json = { correctionMark: { correctionId: 'c-2', importedAt: '2026-12-17T00:12:00Z', changedItemNames: ['HbA1c'] }, reportReviewState: 'pending-corrected' }

type Call = { url: string; method: string; body: Json | null }
/** 詳細は server.detail の今の中身を返す（null なら 500）。書き込みは post が答える。 */
type Server = { detail: Json | null; hold?: Promise<void>; post?: (url: string, body: Json) => Response }
function serve(server: Server): Call[] {
  const calls: Call[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : null
      calls.push({ url, method, body })
      if (method === 'POST') return server.post?.(url, body ?? {}) ?? json({ type: 'about:blank', status: 404 }, 404)
      if (!url.startsWith('/api/patients/p-1/lab-followups/f-1')) return json({ type: 'about:blank', status: 404 }, 404)
      await server.hold
      return server.detail === null ? json({ status: 500 }, 500) : json(server.detail)
    }),
  )
  return calls
}

async function show(session: Session, server: Server) {
  const calls = serve(server)
  render(<LabFollowUpDetail patient={p1} session={session} followUpId="f-1" onOpenReport={() => undefined} onBackToList={() => undefined} />)
  await screen.findByRole('heading', { name: /^結果への対応/ })
  return calls
}

// ---------- 画面の文（#1169 の【画面の設計】3節から写した） ----------

const HEAD = { false: 'この結果がこの患者のものかを、医師がまだ確かめていません。', true: '同じ検体かもしれない別の結果が、この患者から取り消されています。' } as const
const BODY = {
  false: '同じ検体かもしれない別の結果が、この患者から取り消されました。採り直した正しい検体のこともあります。',
  true: '医師が取消の知らせを確かめたと記録していますが、この患者のものと決まったわけではありません。',
} as const
const STAFF_NEXT = '医師の「未確認の結果」の［知らせ］に、この取消が出ています。医師が記録したら、［読み直す］を押してください。'
const ASK = '連絡の前に、伝えてよいかを、指示した医師（架空 一郎）に確かめてください。'
const RETELL_FALSE = 'この結果は、12/16 11:20 に電話で伝えています。伝え直しが要るかを、指示した医師（架空 一郎）に確かめてください。'
const RETELL_TRUE = 'この結果は、12/16 11:20 に電話で伝えています。伝え直しについて医師から聞いていなければ、指示した医師（架空 一郎）に確かめてください。'
const GIVEN_UP = 'この指示は取り下げられています。連絡は続けません。'
const ACTIONS = [ASK, RETELL_FALSE, RETELL_TRUE, GIVEN_UP]
const BULLETS = [
  'この患者のもの：「未確認の結果」の［知らせ］で、取消の知らせを確かめたと記録します。',
  'この患者のものでない：開いた画面の［結び付けを確かめる］から取り消します。',
  'まだ判断できない：記録も取り下げもせずに残します。対応済みにはできないままです。',
]
const DOCTOR_RETELL = 'この結果は、12/16 11:20 に電話で伝えています。伝え直しが要るかを判断してください。'
const NOT_TOLD_TITLE = '知らせが出ていないとき'
const NOT_TOLD = '知らせが出るのは、この結果を確認した医師と、対応を指示した医師です。出ていなければ、指示した医師（架空 一郎）に頼んでください。'
const NOT_TOLD_OPEN = '頼めないときは、結果を確かめたうえで、この指示を取り下げ、検査結果の画面の［対応を指示する］で指示し直してください。あなたにも知らせが出ます。'
const NOT_TOLD_CLOSED = '頼めないときは、結果を確かめたうえで、検査結果の画面の［対応を指示する］で指示してください。あなたにも知らせが出ます。'
const REASON = '医師が取消の知らせを確かめたと記録するまで、対応済みにできません。'
/** 「確かめた」を「伝えてよい」と読ませる文（FS-9）。 */
const SAFE = /伝えてかまいません|伝えて(も)?問題|伝えられます|伝えてください|確かめられました|この患者のものと(確かめ|分かり)|疑いはなくなり/

/** その見出しの文を持つ注意の囲み。 */
function notice(confirmed: boolean): HTMLElement {
  const hit = screen.getAllByRole('status').filter((e) => squeeze(e.textContent).includes(squeeze(HEAD[`${confirmed}`])))
  expect(hit, '同じ検体の取消の注意').toHaveLength(1)
  return hit[0]!
}
const inOrder = (text: string, parts: readonly string[]) => {
  const at = parts.map((p) => text.indexOf(squeeze(p)))
  expect(parts.filter((_, i) => at[i]! < 0), `ない文がある：${text}`).toEqual([])
  expect(at).toEqual([...at].sort((a, b) => a - b))
}
const completeButton = () => screen.getByRole('button', { name: '対応済みにする' }) as HTMLButtonElement
/** ［対応済みにする］を押せない理由の並び。 */
const reasons = () => {
  let panel: HTMLElement | null = completeButton()
  while (panel !== null && within(panel).queryAllByRole('listitem').length === 0) panel = panel.parentElement
  return panel === null ? [] : within(panel).getAllByRole('listitem').map((li) => li.textContent)
}
const reread = () => screen.getByRole('button', { name: '読み直す' }) as HTMLButtonElement

describe('FS-9・HZ-572 担当（看護師・医事職員）と、読むだけの管理栄養士に出す注意（3.1）', () => {
  const states = [
    ['開いている・伝えた記録なし', {}, ASK, ASK],
    ['開いている・つながった試みあり', openTold, RETELL_FALSE, RETELL_TRUE],
    ['対応済み', completed, RETELL_FALSE, RETELL_TRUE],
    ['取り下げ・伝えた記録なし', withdrawn, GIVEN_UP, GIVEN_UP],
    ['取り下げ・伝えた後', { ...withdrawn, ...told }, RETELL_FALSE, RETELL_TRUE],
  ] as const
  const staff = [['看護師', nurse], ['医事職員', clerk], ['管理栄養士', dietitian]] as const

  it.each(staff.flatMap(([role, session]) => states.map(([state, over, whenFalse, whenTrue]) => [role, state, session, over, whenFalse, whenTrue] as const)))(
    '%s・%s：確かめ待ちでも、医師が確かめた後でも、次の行動が1つだけ出る。「伝えてよい」と読める文がない',
    async (_role, _state, session, over, whenFalse, whenTrue) => {
      for (const [confirmed, action] of [[false, whenFalse], [true, whenTrue]] as const) {
        await show(session, { detail: followUp(over, doubt(confirmed)) })
        const text = squeeze(notice(confirmed).textContent)
        inOrder(text, [HEAD[`${confirmed}`], BODY[`${confirmed}`], action, ...(confirmed ? [] : [STAFF_NEXT])])
        expect(ACTIONS.filter((a) => page().includes(squeeze(a)))).toEqual([action])
        expect(page()).not.toContain(squeeze(HEAD[`${!confirmed}`]))
        expect(text).not.toMatch(SAFE)
        expect(within(notice(confirmed)).queryAllByRole('button', { name: '読み直す' })).toHaveLength(confirmed ? 0 : 1)
        expect(page()).not.toContain(squeeze(NOT_TOLD_TITLE)) // 医師への案内は出さない
        cleanup()
      }
    },
  )

  it.each([['看護師', nurse], ['医事職員', clerk]] as const)('%s：検体の取り違えの疑いもある指示では、「伝えないでください」の後に注意を出し、次の行動（伝えてよいかを確かめる）を出さない', async (_role, session) => {
    for (const confirmed of [false, true]) {
      await show(session, { detail: followUp(suspect, doubt(confirmed)) })
      inOrder(page(), ['検体の取り違えの疑いがあります。この結果を伝えないでください。', HEAD[`${confirmed}`], BODY[`${confirmed}`]])
      expect(ACTIONS.filter((a) => page().includes(squeeze(a)))).toEqual([])
      expect(page()).not.toContain('伝えてよいかを')
      cleanup()
    }
  })

  it('知らせの順：この注意 → 取り込めていない訂正 → 結果が訂正された → 医師の確認待ち', async () => {
    await show(nurse, { detail: followUp(blocked, corrected, doubt(false)) })
    inOrder(page(), [HEAD.false, '取り込めていません。', '結果が訂正されました', '医師が訂正後の値をまだ確認していません。'])
  })
})

describe('FS-9・HZ-572 医師に出す注意（3.2）', () => {
  it.each([
    ['開いている・伝えた記録なし', {}, false, NOT_TOLD_OPEN],
    ['開いている・つながった試みあり', openTold, true, NOT_TOLD_OPEN],
    ['対応済み', completed, true, NOT_TOLD_CLOSED],
    ['取り下げ・伝えた記録なし', withdrawn, false, NOT_TOLD_CLOSED],
  ] as const)('%s・確かめ待ち：3つの道と、閉じた「知らせが出ていないとき」（頼む道と、指示し直す道）が出る', async (_state, over, wasTold, whenAway) => {
    await show(physician, { detail: followUp(over, doubt(false)) })
    const el = notice(false)
    const text = squeeze(el.textContent)
    inOrder(text, [HEAD.false, `${BODY.false}［この報告の結果を開く］で確かめてください。`, ...BULLETS])
    expect(text.includes(squeeze(DOCTOR_RETELL))).toBe(wasTold)
    expect(ACTIONS.filter((a) => page().includes(squeeze(a)))).toEqual([]) // 担当への「医師に確かめてください」を医師に出さない
    expect(within(el).getAllByRole('button', { name: '読み直す' })).toHaveLength(1)
    const details = el.querySelector('details')!
    expect(details.open).toBe(false)
    expect(squeeze(details.querySelector('summary')!.textContent)).toBe(squeeze(NOT_TOLD_TITLE))
    inOrder(squeeze(details.textContent), [NOT_TOLD, whenAway])
    expect(text).not.toContain(squeeze(whenAway === NOT_TOLD_OPEN ? NOT_TOLD_CLOSED : NOT_TOLD_OPEN))
    expect(screen.getByRole('button', { name: 'この報告の結果を開く' })).toBeTruthy() // 案内するボタンが、どの状態でもある
  })

  it.each([
    ['開いている・伝えた記録なし', {}, false],
    ['開いている・つながった試みあり', openTold, true],
    ['対応済み', completed, true],
  ] as const)('%s・医師が確かめた後：決まったわけではないと書き、確かめる道と取り消す道を示す', async (_state, over, wasTold) => {
    await show(physician, { detail: followUp(over, doubt(true)) })
    const text = squeeze(notice(true).textContent)
    inOrder(text, [HEAD.true, BODY.true, '［この報告の結果を開く］で確かめ、この患者のものでなければ、［結び付けを確かめる］から取り消してください。'])
    expect(text.includes('伝える前に［この報告の結果を開く］')).toBe(!wasTold) // もう伝えた指示に「伝える前に」と言わない
    expect(text.includes(squeeze(DOCTOR_RETELL))).toBe(wasTold)
    expect(text).not.toMatch(SAFE)
    expect(page()).not.toContain(squeeze(NOT_TOLD_TITLE))
    expect(screen.queryByRole('button', { name: '読み直す' })).toBeNull()
  })
})

describe('FS-9 疑いのない指示では、注意も［読み直す］も増えず、今までどおり対応済みにできる', () => {
  it.each([['看護師', nurse], ['医事職員', clerk], ['医師', physician]] as const)('%s', async (_role, session) => {
    await show(session, { detail: followUp() })
    await settle()
    expect(page()).not.toMatch(/同じ検体かもしれない|確かめたと記録/)
    expect(screen.queryAllByRole('status')).toEqual([])
    expect(screen.queryByRole('button', { name: '読み直す' })).toBeNull()
    expect(completeButton().disabled).toBe(false)
    expect(reasons()).toEqual([])
  })
})

describe('FS-10・HZ-572 ［対応済みにする］を押せない理由と、409（3.3）', () => {
  it.each([
    ['看護師', nurse, {}, '先に［訂正後の値を見たと記録する］を押してください。'],
    ['医事職員', clerk, { correctionValuesWithheld: true }, '看護師か医師が訂正後の値を見たと記録するまで、対応済みにできません。'],
    ['医師', physician, {}, '先に［訂正後の値を見たと記録する］を押してください。'],
  ] as const)('%s：理由が4つ重なっても全部出し、取り違えの疑いの次に置く', async (_role, session, over, correction) => {
    await show(session, { detail: followUp(suspect, corrected, over, doubt(false)) })
    expect(completeButton().disabled).toBe(true)
    expect(reasons()).toEqual(['検体の取り違えの疑いが消えるまで、対応済みにできません。', REASON, '医師が訂正後の値を確認し直すまで、対応済みにできません。', correction])
  })

  it.each([['看護師', nurse], ['医事職員', clerk], ['医師', physician]] as const)('%s：確かめ待ちの間だけ押せない。連絡の試みは記録できる。医師が確かめた後は、注意が残っていても押せる', async (_role, session) => {
    await show(session, { detail: followUp(doubt(false)) })
    expect(completeButton().disabled).toBe(true)
    expect(reasons()).toEqual([REASON])
    expect((screen.getByRole('button', { name: '連絡の試みを記録する' }) as HTMLButtonElement).disabled).toBe(false)
    cleanup()
    await show(session, { detail: followUp(doubt(true)) })
    expect(completeButton().disabled).toBe(false)
    expect(reasons()).toEqual([])
  })

  it('窓を開いた後に別の結果が取り消された（409）：窓の中に同じ文を出し、記録したと言わず、読み直した注意と押せない理由を出す', async () => {
    const server: Server = {
      detail: followUp(),
      post: () => {
        server.detail = followUp(doubt(false))
        return json({ type: 'urn:zero:problem:lab-followup-specimen-doubt', title: 'x', status: 409 }, 409)
      },
    }
    const calls = await show(nurse, server)
    fireEvent.click(completeButton())
    const dialog = await screen.findByRole('dialog')
    fireEvent.change(within(dialog).getByLabelText('伝えた方法'), { target: { value: 'phone' } })
    fireEvent.click(within(dialog).getByRole('button', { name: '対応済みにする' }))
    await waitFor(() => expect(squeeze(dialog.textContent)).toContain(squeeze(REASON)))
    await waitFor(() => expect(calls.filter((c) => c.method === 'GET')).toHaveLength(2))
    fireEvent.click(within(dialog).getByRole('button', { name: '最新の内容を読み直す' }))
    await settle()
    for (const d of screen.queryAllByRole('dialog')) fireEvent.click(within(d).getByRole('button', { name: 'やめる' })) // 窓が残る作りなら閉じる
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(notice(false)).toBeTruthy()
    expect(completeButton().disabled).toBe(true)
    expect(reasons()).toEqual([REASON])
    expect(page()).not.toContain('対応済みにしました')
    expect(calls.filter((c) => c.method === 'POST')).toHaveLength(1)
  })
})

describe('FS-10・HZ-572 確かめ待ちの注意の［読み直す］（3.3）', () => {
  const memo = () => screen.getByRole('textbox', { name: /メモ/ }) as HTMLTextAreaElement
  const result = () => screen.getByRole('combobox', { name: '結果' }) as HTMLSelectElement
  const write = () => {
    fireEvent.change(result(), { target: { value: 'reached' } })
    fireEvent.change(memo(), { target: { value: '書きかけの架空のメモ' } })
  }
  const kept = () => expect([result().value, memo().value]).toEqual(['reached', '書きかけの架空のメモ'])
  const press = () => {
    reread().focus()
    fireEvent.click(reread())
  }

  it('医師が記録していれば、注意が変わって対応済みにできる。書きかけの試みは残り、フォーカスは画面の見出しへ', async () => {
    const server: Server = { detail: followUp(doubt(false)) }
    await show(nurse, server)
    write()
    server.detail = followUp(doubt(true))
    press()
    await waitFor(() => expect(completeButton().disabled).toBe(false))
    expect(notice(true)).toBeTruthy()
    kept()
    await waitFor(() => expect(document.activeElement).toBe(screen.getByRole('heading', { name: /^結果への対応/ })))
  })

  it('まだ記録されていなければ注意が残り、書きかけの試みも残って、フォーカスはボタンのまま', async () => {
    const calls = await show(nurse, { detail: followUp(doubt(false)) })
    write()
    press()
    await waitFor(() => expect(calls.filter((c) => c.method === 'GET')).toHaveLength(2))
    await settle()
    expect(notice(false)).toBeTruthy()
    kept()
    expect(document.activeElement).toBe(reread())
  })

  it('読めなければ、そう書いて今の注意と書きかけを残し、もう一度押せる', async () => {
    const server: Server = { detail: followUp(doubt(false)) }
    await show(nurse, server)
    write()
    server.detail = null
    press()
    await waitFor(() => expect(page()).toContain('最新の内容を読み込めませんでした。通信を確かめて、もう一度［読み直す］を押してください。'))
    expect(completeButton().disabled).toBe(true)
    kept()
    server.detail = followUp(doubt(true))
    press()
    await waitFor(() => expect(completeButton().disabled).toBe(false))
    expect(page()).not.toContain('最新の内容を読み込めませんでした')
    kept()
  })

  it('待つ間に別の欄へ移って書いていれば、フォーカスを動かさず、その間の書き足しも消さない', async () => {
    let release = () => undefined as void
    const server: Server = { detail: followUp(doubt(false)) }
    await show(nurse, server)
    write()
    server.hold = new Promise<void>((r) => {
      release = r
    })
    server.detail = followUp(doubt(true))
    press()
    memo().focus()
    fireEvent.change(memo(), { target: { value: '待つ間に書き足した架空のメモ' } })
    await act(async () => release())
    await waitFor(() => expect(completeButton().disabled).toBe(false))
    await settle()
    expect(document.activeElement).toBe(memo())
    expect(memo().value).toBe('待つ間に書き足した架空のメモ')
  })
})

describe('FS-11・HZ-572 詳細の応答に specimenDoubt の項目がない・形が違うときは「読み込めませんでした」にし、疑いなしとして対応済みにさせない', () => {
  it.each([
    ['項目がない', (d: Json) => delete d.specimenDoubt],
    ['confirmedByPhysician がない', (d: Json) => (d.specimenDoubt = {})],
  ])('%s', async (_name, spoil) => {
    const detail = followUp()
    spoil(detail)
    serve({ detail })
    render(<LabFollowUpDetail patient={p1} session={nurse} followUpId="f-1" />)
    expect(await screen.findByText(/結果への対応を読み込めませんでした/)).toBeTruthy()
    expect(screen.queryByRole('button', { name: '対応済みにする' })).toBeNull()
  })
})
