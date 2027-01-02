// #1539 の実装者の試験（HZ-003・HZ-007）。受入テスト（lateResponse.acceptance）が見ていないところ：移り終えた後に届く結果の文の全体（チケットの【画面の設計】(3) の表の行ごと）、
// 確かめの文（(1) の残りの行）、知らせの置き場と消えるとき、ロックの後の知らせ、ログアウトの途中の答え、共通の口を通らない移り先・押し直しでの読み込みの中止（(5)）。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import App from '../App'
import { resetBoundUser } from '../auth/http'
import type { Session } from '../auth/session'
import { json, problem } from '../nextVisit/testkit'
import { registerLostText } from './compareStep'

// 継続管理の集計は、共通の口（guard）を通らずに画面を替える（setView の守りを見るため）。中身は関係しないので差し替える
vi.mock('../care/metrics/MetricsScreen', () => ({ MetricsScreen: ({ onDrill }: { onDrill: (drill: unknown, memo: unknown) => void }) => <button onClick={() => onDrill({}, {})}>集計から一覧へ</button> }))
vi.mock('../care/metrics/MetricListScreen', () => ({ MetricListScreen: () => <h1>集計から開いた一覧</h1> }))

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

type Json = Record<string, unknown>
type Answer = Response | Promise<Response>

// ───────── 架空の患者と、偽のサーバー ─────────

const at = '2026-12-01T00:00:00Z'
const staff = { staffId: 's-1', displayName: '試験 事務' }
/** hanako・naomi は登録に来た人、taro・jiro は前からいる患者（同一人物の疑いで結ばれている。taro は naomi とも）。 */
const patients = {
  hanako: { patientId: 'p-9', patientNumber: '12399', name: '試験　花子', nameKana: 'シケン　ハナコ', birthDate: '1990-02-02', age: 36, sex: 'female' },
  naomi: { patientId: 'p-7', patientNumber: '12407', name: '架空　直美', nameKana: 'カクウ　ナオミ', birthDate: '1966-06-06', age: 60, sex: 'female' },
  taro: { patientId: 'p-3', patientNumber: '12340', name: '見本　太郎', nameKana: 'ミホン　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male' },
  jiro: { patientId: 'p-4', patientNumber: '12357', name: '見本　太朗', nameKana: 'ミホン　タロウ', birthDate: '1975-05-05', age: 51, sex: 'male' },
} as const
type Key = keyof typeof patients
const keys = Object.keys(patients) as Key[]
const num7 = (k: Key) => patients[k].patientNumber.padStart(7, '0')
const session: Session = {
  userId: 'doctor-01', tenantCode: 'kakuu-01', displayName: '試験 職員', roles: ['physician'], idleTimeoutSeconds: 600, environment: null,
  permissions: [
    'patient.basic.read', 'patient.register', 'patient.register.view', 'patient.duplicate_flag', 'patient.duplicate_flag.view', 'record.history.read', 'record.history.read.view', 'allergy.record.view', 'lab_result.respond.view', 'prescription.print.view',
    'document.write.view', 'document.print.view', 'record.nutrition.write', 'care.task.read', 'lab_result.confirm.view',
  ],
}

const another: Session = { ...session, userId: 'doctor-02', displayName: '試験 別職員' }

class Server {
  calls: { method: string; url: string; body: Json }[] = []
  private locked = false
  /** いまログインしている利用者。 */
  user = session
  /** 登録の答え・患者の詳細の答え・ログアウトの答え。試験ごとに差し替える。 */
  register: (body: Json) => Answer = (body) => created(body.nameKana === 'シケン ハナコ' ? 'hanako' : 'naomi')
  detail: (k: Key) => Answer = (k) => json(detailOf(k))
  logout: () => Answer = () => new Response(null, { status: 204 })
  constructor() {
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {}
      this.calls.push({ method, url, body })
      if (url === '/api/auth/session') return json(this.locked ? { locked: true, userId: this.user.userId, tenantCode: this.user.tenantCode } : this.user)
      if (url === '/api/auth/lock') this.locked = true
      if (url === '/api/auth/login') {
        this.locked = false
        return json(this.user)
      }
      if (url === '/api/auth/logout') return this.logout()
      if (url.startsWith('/api/auth/')) return new Response(null, { status: 204 })
      if (url === '/api/patients/search') return json({ results: keys.filter((k) => Number(body.patientNumber) === Number(patients[k].patientNumber)).map((k) => ({ ...patients[k], hasSameKana: false, hasActiveIdentityLink: false })), truncated: false })
      if (url === '/api/patients' && method === 'POST') return this.register(body)
      const allergies = /^\/api\/patients\/(p-\d)\/allergies/.exec(url)
      if (allergies !== null) return json(unconfirmedAllergies(allergies[1]!))
      const read = /^\/api\/patients\/(p-\d)(\?.*)?$/.exec(url)
      return read !== null && method === 'GET' ? this.detail(keys.find((k) => patients[k].patientId === read[1])!) : json({}, 404)
    }))
  }
  sessionAsks = () => this.calls.filter((c) => c.url === '/api/auth/session').length
  readsOf = (k: Key) => this.calls.filter((c) => new RegExp(`^/api/patients/${patients[k].patientId}\\?`).test(c.url)).length
  registrations = () => this.calls.filter((c) => c.method === 'POST' && c.url === '/api/patients')
}
const created = (k: Key) => json({ patientId: patients[k].patientId, patientNumber: patients[k].patientNumber, demographicsVersionId: 'v-1', version: 1 }, 201)
const detailOf = (k: Key): Json => {
  const others: Key[] = k === 'taro' ? ['jiro', 'naomi'] : k === 'jiro' ? ['taro'] : []
  return {
    ...patients[k], hasSameKana: false, hasActiveIdentityLink: others.length > 0, demographicsVersion: { versionId: 'v-1', version: 1, changeKind: 'registration', recordedAt: at, recordedBy: staff }, postalCode: null, address: null, phone: null,
    registeredAt: at, registeredBy: staff, pendingCorrectionReview: false, versions: [], identityLinkHistory: [],
    identityLinks: others.map((o) => ({ linkId: `l-${o}`, otherPatient: patients[o], reason: '架空の理由', createdAt: at, createdBy: staff, removal: null })),
  }
}
const unconfirmedAllergies = (patientId: string): Json => ({
  patientId, readAt: at, visibleCategories: ['drug', 'food', 'other'], hiddenCategories: [], linkedPatients: [], history: null, openToken: 'token',
  summary: { overall: 'unconfirmed', presentCategories: [], unconfirmedCategories: ['drug', 'food', 'other'], noneConfirmedCategories: [], oldestConfirmedOn: null },
  categories: ['drug', 'food', 'other'].map((category) => ({ category, status: 'unconfirmed', stateEventId: null, stateVersion: 0, noneConfirmation: null, entries: [] })),
})
/** 届けるまで止めておく応答（頼まれた順に届ける）。 */
const held = () => {
  const waiting: ((r: Answer) => void)[] = []
  return {
    reply: () => new Promise<Response>((r) => void waiting.push(r)),
    asked: () => waitFor(() => expect(waiting.length, '止める要求が、まだ送られていない').toBeGreaterThan(0)),
    deliver: async (answer: Answer) => {
      expect(waiting.length, '届ける応答がない').toBeGreaterThan(0)
      await act(async () => waiting.shift()!(answer))
      await settle()
    },
  }
}
type Held = ReturnType<typeof held>

// ───────── 画面の操作と照らし ─────────

const settle = () => act(async () => new Promise((r) => setTimeout(r, 20)))
const button = (name: string | RegExp, scope: HTMLElement = document.body) => within(scope).getByRole('button', { name })
const press = (name: string | RegExp, scope?: HTMLElement) => {
  const b = button(name, scope)
  b.focus()
  fireEvent.click(b, { detail: 1 })
}
const type = (label: string, value: string) => fireEvent.change(screen.getByLabelText(label), { target: { value } })
const main = () => screen.getByRole('main')
const banner = () => screen.getByRole('region', { name: '開いている患者' })
const nav = () => screen.getByRole('navigation', { name: '業務の行き先' })
const leaveDialog = () => screen.queryByRole('dialog', { name: /(画面を移る|ログアウトする)前に確かめてください/ })
const settleLeave = async () => {
  if (leaveDialog() !== null) press('入力を捨てて移る', leaveDialog()!)
  await settle()
}
const go = async (name: string | RegExp) => {
  press(name, nav())
  await settleLeave()
}
const start = async () => {
  const server = new Server()
  render(<App />)
  await screen.findByRole('navigation', { name: '業務の行き先' })
  await settle()
  return server
}
const fill = async (k: 'hanako' | 'naomi') => {
  await go('新しい患者を登録する')
  type('氏名（漢字またはアルファベット）*', patients[k].name.replace('　', ' '))
  type('氏名（カナ）*', patients[k].nameKana.replace('　', ' '))
  type('生年月日*', patients[k].birthDate.replaceAll('-', ''))
  fireEvent.click(screen.getByRole('radio', { name: '女' }))
}
/** 登録を送り、応答を待っている。 */
const send = async (server: Server, k: 'hanako' | 'naomi' = 'hanako'): Promise<Held> => {
  await fill(k)
  const answer = held()
  const before = server.register
  server.register = answer.reply
  press('登録する')
  await answer.asked()
  server.register = before
  return answer
}
const pressRow = async (k: Key) => {
  await go(/患者を探す/)
  type('患者ID', patients[k].patientNumber)
  press('探す')
  fireEvent.keyDown(await screen.findByRole('row', { name: new RegExp(num7(k)) }), { key: 'Enter' })
}
const open = async (k: Key) => {
  await pressRow(k)
  await waitFor(() => expect(banner().textContent).toContain(patients[k].name))
  await settle()
}
const reauthenticate = async (server: Server, as: Session = session) => {
  const dialog = await screen.findByRole('dialog', { name: '画面ロック' })
  await settle()
  server.user = as
  fireEvent.change(within(dialog).getByLabelText('パスワード'), { target: { value: 'dummy-password-for-test' } })
  fireEvent.change(within(dialog).getByLabelText('ワンタイムコード'), { target: { value: '000000' } })
  press('再認証', dialog)
  await settle()
}
const lockAndUnlock = async (server: Server) => {
  press('ロック', screen.getByRole('banner'))
  await reauthenticate(server)
  await screen.findByRole('navigation', { name: '業務の行き先' })
  await settle()
}

const CLOSE = 'この知らせを閉じる'
/** 前の登録の知らせ（種類の見出しと文。ボタンの名前は除く）。 */
const lates = () => [...document.querySelectorAll<HTMLElement>('.notice, [data-kind]')].filter((n) => /に送った前の登録/.test(n.textContent))
const texts = () => lates().map((n) => n.textContent.replace(CLOSE, '').trim())
const shownHeading = () => within(main()).getAllByRole('heading', { level: 1 })[0]!.textContent
const TIME = '10:12'
const at1012 = new Date('2026-12-12T01:12:00Z')

beforeEach(() => void vi.useFakeTimers({ toFake: ['Date'], now: at1012 }))
afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

// ───────── (3) 結果の文（移り終えた後に届く） ─────────

const WAITING = `お知らせ${TIME} に送った前の登録の結果を待っています。分かったら、ここに出します。`
const REGISTERED = `完了${TIME} に送った前の登録は、登録できました。患者ID 0012399。開くときは、［患者を探す］でこの患者IDを入れてください。`
const REUSED = `注意${TIME} に送った前の登録の画面から、既に患者が登録されています（患者ID 0012399）。最後に送った内容とは違います。［患者を探す］でこの患者IDを入れて開き、登録された内容を確かめてください。`
const OTHER = 'いま開いている患者とは別の人です。'
const CUE_HERE = '（カナ「シケン　ハナコ」、生年月日 1990/02/02）'
const CUE_THERE = 'カナと生年月日は、［患者を探す］の画面に出ます。'
const UNCLEAR = `注意${TIME} に送った前の登録は、できたかどうか分かっていません。入れ直す前に、［患者を探す］で、登録されているかを確かめてください。`
const CANDIDATES = `注意${TIME} に送った前の登録は、まだ登録していません。同じカナ・生年月日の患者がいて、同じ人かどうかの確かめが要ります。入力は残っていません。［新しい患者を登録する］からもう一度入れて、確かめてください。`

/** (3) の表の行。cue：［患者を探す］で手がかりが出る。other：別の患者を開いているときに「別の人」と書く。 */
const rows: Record<string, { answer: () => Answer; text: string; cue?: true; other?: true }> = {
  '登録できた（201）': { answer: () => created('hanako'), text: REGISTERED, other: true },
  '重複の候補（409 duplicate-candidates）': { answer: () => problem(409, 'duplicate-candidates', { candidates: [{ ...patients.taro, hasActiveIdentityLink: false, lastVisitDate: null }], truncated: false, visitInfoAvailable: false }), text: CANDIDATES },
  '登録できなかった（400）': { answer: () => problem(400, 'validation', { errors: { address: ['住所が長すぎます'] } }), text: `エラー${TIME} に送った前の登録は、できませんでした。入力は残っていません。［新しい患者を登録する］からもう一度入れてください。` },
  '登録できなかった（ほかの 4xx）': { answer: () => problem(415, ''), text: `エラー${TIME} に送った前の登録は、できませんでした。入力は残っていません。［新しい患者を登録する］からもう一度入れてください。` },
  '権限がない（403）': { answer: () => problem(403, 'forbidden'), text: `エラー${TIME} に送った前の登録は、登録する権限がないため、できませんでした。入力は残っていません。必要なら管理者に頼んでください。` },
  '既に登録（409 request-id-reused。患者IDあり）': { answer: () => problem(409, 'request-id-reused', { registeredPatient: { patientId: 'p-9', patientNumber: '12399' } }), text: REUSED, other: true },
  '既に登録（409 request-id-reused。患者IDなし）': { answer: () => problem(409, 'request-id-reused'), text: `注意${TIME} に送った前の登録の画面から、既に患者が登録されています。入れ直さずに、［患者を探す］で探して、登録された内容を確かめてください。`, cue: true },
  '分からない（503）': { answer: () => problem(503, 'commit-outcome-unknown'), text: UNCLEAR, cue: true },
  '分からない（切断）': { answer: () => Promise.reject(new TypeError('offline')), text: UNCLEAR, cue: true },
  '分からない（201 の本文を読めない）': { answer: () => json({}, 201), text: UNCLEAR, cue: true },
}

describe('#1539 画面の設計 (2)・(3)（HZ-003・HZ-007）：登録を送って移り終えた後に届いた結果は、登録されていないと分かる失敗も含めて、決めた文で1件だけ知らせる', () => {
  it.each(Object.keys(rows))('%s：移った直後から「待っています」が出て、同じ場所で結果に替わる。候補・欄の誤りも、前の人の氏名・カナ・生年月日も出ない。別の患者を開くと、別の人であることを書く', async (name) => {
    const row = rows[name]!
    const server = await start()
    const answer = await send(server)
    vi.setSystemTime(new Date('2026-12-12T01:20:00Z'))
    await go('同一人物の疑いの一覧')
    expect(texts()).toEqual([WAITING])
    expect(within(lates()[0]!).queryByRole('button'), '待っている間は閉じられない').toBeNull()
    const place = lates()[0]
    const asks = server.sessionAsks()
    await answer.deliver(row.answer())
    const cue = (here: boolean) => (row.cue === true ? (here ? CUE_HERE : CUE_THERE) : '')
    expect(texts()).toEqual([row.text + cue(false)])
    expect(lates()[0], '同じ場所で替わる').toBe(place)
    expect(within(lates()[0]!).getByRole('button', { name: CLOSE })).toBeTruthy()
    expect(document.body.textContent).not.toMatch(/試験　?花子|シケン|ハナコ|1990|住所が長すぎます|見本/)
    // 403 は、知らせるのと一緒に、セッションの状態を問い直す（UI-6-6）
    expect(server.sessionAsks() - asks).toBe(name.startsWith('権限がない') ? 1 : 0)
    await go(/患者を探す/)
    expect(texts()).toEqual([row.text + cue(true)])
    await open('taro')
    expect(texts()).toEqual([row.text + (row.other === true ? OTHER : cue(false))])
    expect(server.registrations()).toHaveLength(1)
    expect(server.readsOf('hanako')).toBe(0)
  })

  it('401（失効）は、離れた後でも知らせにせず、すぐログインの画面にする', async () => {
    const server = await start()
    const answer = await send(server)
    await go('同一人物の疑いの一覧')
    await answer.deliver(new Response('', { status: 401 }))
    expect(screen.queryByRole('navigation', { name: '業務の行き先' })).toBeNull()
    expect(document.body.textContent).not.toContain('前の登録')
  })

  it('HZ-003：分からない → 送り直しが 400 で入力に戻る → 直して登録し直す途中で移り、403 が届く：最初の送信が通っていないとは言えないので「分かっていません」のまま', async () => {
    const server = await start()
    const first = await send(server)
    await first.deliver(problem(503, 'commit-outcome-unknown'))
    server.register = () => problem(400, '')
    press('登録されたか確かめる')
    await screen.findByRole('button', { name: '登録する' })
    const again = held()
    server.register = again.reply
    press('登録する')
    await again.asked()
    await go('同一人物の疑いの一覧')
    await again.deliver(problem(403, 'forbidden'))
    expect(texts()).toEqual([UNCLEAR + CUE_THERE])
  })

  it('対照：分からない → 送り直しで候補が出た（登録されていないと分かった）→［別人として登録する］の途中で移り、400 が届く：「できませんでした」と出る', async () => {
    const server = await start()
    const first = await send(server)
    await first.deliver(problem(503, 'commit-outcome-unknown'))
    server.register = rows['重複の候補（409 duplicate-candidates）']!.answer
    press('登録されたか確かめる')
    const again = held()
    const distinct = await screen.findByRole('button', { name: '別人として登録する' })
    server.register = again.reply
    fireEvent.click(distinct, { detail: 0 })
    await again.asked()
    await go('同一人物の疑いの一覧')
    await again.deliver(problem(400, ''))
    expect(texts()).toEqual([rows['登録できなかった（400）']!.text])
  })
})

// ───────── (1) 離れる前の確かめの文と、窓の間に届いた答え ─────────

describe('#1539 画面の設計 (1)（HZ-003）：離れる前の確かめの文は、送った後は「登録されていません」と書かない', () => {
  const SENT = '登録を送りました。できたかどうかは、まだこの画面に出ていません。'
  const SENT_MOVE = `${SENT}移っても、登録は取り消されません。結果は、移った先の画面の上に出します。`
  const SENT_LOGOUT = `${SENT}ログアウトしても登録は取り消されませんが、結果の知らせは出ません。この画面に残って、結果を待ってください。`
  const DONE = 'この登録の画面から、既に患者が登録されています。'
  const scenes: Record<string, { to: (server: Server) => Promise<unknown>; move: string; logout: string }> = {
    '入力中': { to: () => fill('hanako'), move: '入力した内容は登録されていません。入力を捨てて移りますか。', logout: '入力した内容は登録されていません。入力を捨ててログアウトしますか。' },
    '送信中': { to: (server) => send(server), move: SENT_MOVE, logout: SENT_LOGOUT },
    '［登録されたか確かめる］の送り直し中': {
      to: async (server) => {
        await (await send(server)).deliver(problem(503, 'commit-outcome-unknown'))
        const again = held()
        server.register = again.reply
        press('登録されたか確かめる')
        await again.asked()
      },
      move: SENT_MOVE,
      logout: SENT_LOGOUT,
    },
    '409 request-id-reused の後': {
      to: async (server) => (await send(server)).deliver(rows['既に登録（409 request-id-reused。患者IDあり）']!.answer()),
      move: `${DONE}移ると、入力した内容は消えます。登録された患者の確かめ方は、移った先の画面の上に出します。`,
      logout: `${DONE}ログアウトすると、この案内は消えます。先に、登録された患者を確かめてください。`,
    },
  }
  const line = () => leaveDialog()!.querySelector('p')!.textContent
  it.each(Object.keys(scenes))('%s：移るときと、ログアウトするとき', async (name) => {
    const { to, move, logout } = scenes[name]!
    const server = await start()
    await to(server)
    press('同一人物の疑いの一覧', nav())
    expect(line()).toBe(move)
    press('この画面に残る', leaveDialog()!)
    press('ログアウト', screen.getByRole('banner'))
    expect(line()).toBe(logout)
  })

  it.each([
    ['患者IDあり', REUSED, ''],
    ['患者IDなし', rows['既に登録（409 request-id-reused。患者IDなし）']!.text, CUE_THERE],
  ])('409 request-id-reused（%s）と出てから移ると、確かめ方が移った先に出る', async (kind, text, cue) => {
    const server = await start()
    await (await send(server)).deliver(rows[`既に登録（409 request-id-reused。${kind}）`]!.answer())
    expect(texts(), '登録の画面にいる間は、画面の案内だけ').toEqual([])
    await go('同一人物の疑いの一覧')
    expect(texts()).toEqual([text + cue])
  })

  it('確かめの窓が出ている間に 401 が届いたら、持たずに、すぐログインの画面にする', async () => {
    const server = await start()
    const answer = await send(server)
    press('同一人物の疑いの一覧', nav())
    await answer.deliver(new Response('', { status: 401 }))
    expect(screen.queryByRole('navigation', { name: '業務の行き先' })).toBeNull()
  })

  it('確かめの窓が出ている間に 403 が届いたら、答えるのを待たずにセッションの状態を問い直す。［この画面に残る］で、登録の画面に誤りが出る', async () => {
    const server = await start()
    const answer = await send(server)
    press('同一人物の疑いの一覧', nav())
    const asks = server.sessionAsks()
    await answer.deliver(problem(403, 'forbidden'))
    expect(server.sessionAsks()).toBe(asks + 1)
    expect(main().textContent).not.toContain('この操作の権限がありません')
    press('この画面に残る', leaveDialog()!)
    await settle()
    expect(main().textContent).toContain('この操作の権限がありません。必要なら管理者に頼んでください。')
    expect(texts()).toEqual([])
  })

  it.each(['確かめの窓の間', 'ログアウトの応答を待つ間'])('ログアウトできなかったら、%sに届いた 201 を、ふつうの登録と同じに当てる（ログアウトの応答を待つ間は、患者を読みに行かない）', async (when) => {
    const server = await start()
    const answer = await send(server)
    const out = held()
    server.logout = out.reply
    press('ログアウト', screen.getByRole('banner'))
    if (when === '確かめの窓の間') await answer.deliver(created('hanako'))
    press('入力を捨ててログアウトする', leaveDialog()!)
    await out.asked()
    if (when !== '確かめの窓の間') await answer.deliver(created('hanako'))
    expect(server.readsOf('hanako')).toBe(0)
    await out.deliver(problem(500, 'internal-error'))
    await waitFor(() => expect(shownHeading()).toContain(num7('hanako')))
    expect(document.body.textContent).toContain('ログアウトできませんでした')
    expect(texts()).toEqual([])
  })
})

// ───────── 登録はできて、その患者の読み込み中に移る ─────────

describe('#1539 画面の設計 (3)（HZ-003・HZ-007）：登録した患者を読み込んでいる間に移る', () => {
  it('移った直後に（読みの応答を待たずに）「登録できました」が出る。移る前の確かめは出ない', async () => {
    const server = await start()
    const reading = held()
    server.detail = reading.reply
    await (await send(server)).deliver(created('hanako'))
    await reading.asked()
    press('同一人物の疑いの一覧', nav())
    expect(leaveDialog()).toBeNull()
    await settle()
    expect(texts()).toEqual([REGISTERED])
    await reading.deliver(json(detailOf('hanako')))
    expect(texts()).toEqual([REGISTERED])
    expect(shownHeading()).toContain('同一人物の疑い')
  })

  it('［患者ID … を開く］（request-id-reused の後）の読み込み中に移ったら、「登録できました」でなく「既に登録されています」と出る', async () => {
    const server = await start()
    await (await send(server)).deliver(rows['既に登録（409 request-id-reused。患者IDあり）']!.answer())
    const reading = held()
    server.detail = reading.reply
    press('患者ID 0012399 を開く')
    await reading.asked()
    await go('同一人物の疑いの一覧')
    expect(texts()).toEqual([REUSED])
  })

  it('対照：移らずに待って開けなかったら、今までどおり、患者を探す画面に「登録しました（患者ID …）。患者は開いていません。」だけが出る', async () => {
    const server = await start()
    server.detail = () => problem(500, 'internal-error')
    await (await send(server)).deliver(created('hanako'))
    await waitFor(() => expect(main().textContent).toContain('登録しました（患者ID 0012399）。患者は開いていません。'))
    expect(texts()).toEqual([])
  })

  it('読み込み中にログアウトを押し、ログアウトできなかったら、本体を空にせず、患者を探す画面と「登録できました」を出す', async () => {
    const server = await start()
    const reading = held()
    server.detail = reading.reply
    await (await send(server)).deliver(created('hanako'))
    await reading.asked()
    const out = held()
    server.logout = out.reply
    press('ログアウト', screen.getByRole('banner'))
    await out.asked()
    await out.deliver(problem(500, 'internal-error'))
    expect(document.body.textContent).toContain('ログアウトできませんでした')
    expect(shownHeading()).toContain('患者を探す')
    expect(texts()).toEqual([REGISTERED])
    expect(document.activeElement).not.toBe(document.body)
    await reading.deliver(json(detailOf('hanako')))
    expect(shownHeading()).toContain('患者を探す')
  })

  it('読み込み中にロックしたら、解いた後に、もう登録されていることがあると分かる。消えた画面の続きで画面は替わらない', async () => {
    const server = await start()
    const reading = held()
    server.detail = reading.reply
    await (await send(server)).deliver(created('hanako'))
    await reading.asked()
    await lockAndUnlock(server)
    expect(main().textContent).toContain(registerLostText.unclear)
    const before = main().textContent
    await reading.deliver(problem(500, 'internal-error'))
    expect(main().textContent).toBe(before)
  })
})

// ───────── (3) 置き場・並び・消えるとき ─────────

describe('#1539 画面の設計 (3)（UI-4-7・UI-7-6）：知らせの並びと、消えるとき', () => {
  it('2人分は送った順に並び、後の人の結果が先に届いても入れ替わらない', async () => {
    const server = await start()
    const hanako = await send(server)
    vi.setSystemTime(new Date('2026-12-12T01:15:00Z'))
    const naomi = await send(server, 'naomi')
    await go('同一人物の疑いの一覧')
    await naomi.deliver(problem(503, 'commit-outcome-unknown'))
    expect(texts()).toEqual([WAITING, UNCLEAR.replace(TIME, '10:15') + CUE_THERE])
    await hanako.deliver(created('hanako'))
    expect(texts()).toEqual([REGISTERED, UNCLEAR.replace(TIME, '10:15') + CUE_THERE])
    await go(/患者を探す/)
    expect(texts()[1]).toContain('（カナ「カクウ　ナオミ」、生年月日 1966/06/06）')
  })

  it('［この知らせを閉じる］でその1件だけが消え、フォーカスは画面の見出しに移る', async () => {
    const server = await start()
    const hanako = await send(server)
    vi.setSystemTime(new Date('2026-12-12T01:15:00Z'))
    const naomi = await send(server, 'naomi')
    await go('同一人物の疑いの一覧')
    await hanako.deliver(created('hanako'))
    await naomi.deliver(rows['重複の候補（409 duplicate-candidates）']!.answer())
    press(CLOSE, lates()[0]!)
    expect(texts()).toEqual([CANDIDATES.replace(TIME, '10:15')])
    expect(document.activeElement).toBe(within(main()).getAllByRole('heading')[0])
  })

  it.each(['登録できた（201）', '既に登録（409 request-id-reused。患者IDあり）', '重複の候補（409 duplicate-candidates）'])('%s：画面を移っても、別の患者を開いても、次の人を登録しても残る。患者IDの分かる知らせだけが、その患者を開けたときに消える（開けなかったときは残る）', async (name) => {
    const server = await start()
    const answer = await send(server)
    await go('同一人物の疑いの一覧')
    await answer.deliver(rows[name]!.answer())
    await go('訂正の確かめ待ち（件数を読み込めません）')
    await go('同一人物の疑いの一覧')
    await open('taro')
    await fill('naomi')
    press('登録する')
    await waitFor(() => expect(shownHeading()).toContain(num7('naomi')))
    expect(texts()).toEqual([expect.stringContaining(TIME)])
    server.detail = () => problem(500, 'internal-error')
    await pressRow('hanako')
    await waitFor(() => expect(main().textContent).toContain('患者の基本情報を読み込めませんでした'))
    expect(texts()).toHaveLength(1)
    server.detail = (k) => json(detailOf(k))
    await open('hanako')
    expect(texts()).toHaveLength(name.startsWith('重複') ? 1 : 0)
  })

  it('過去の記録でだけ、面の上に留める包みに入れる（ほかの画面では留めない）', async () => {
    const server = await start()
    const answer = await send(server)
    await open('taro')
    await answer.deliver(created('hanako'))
    expect(lates()[0]!.parentElement!.className).toBe('')
    await go('過去の記録')
    expect(lates()[0]!.parentElement!.className).toContain('lateNotice')
  })
})

// ───────── ロック ─────────

describe('#1539 画面の設計 (3)（HZ-003・UI-6-12）：前の登録の知らせがあるままロックする', () => {
  it.each([
    ['待っている', null],
    ['分からない', () => problem(503, 'commit-outcome-unknown')],
  ])('%s：解いた後は、前の登録の知らせも患者の手がかりも出ず、もう登録されていることがあると分かる。遅れて届いた答えも出ない', async (_name, reply) => {
    const server = await start()
    const answer = await send(server)
    await go('同一人物の疑いの一覧')
    if (reply !== null) await answer.deliver(reply())
    await lockAndUnlock(server)
    if (reply === null) await answer.deliver(created('hanako'))
    expect(texts()).toEqual([])
    expect(main().textContent).toContain(registerLostText.unclear)
    expect(document.body.textContent).not.toMatch(/ハナコ|0012399/)
  })

  it('権限がない（別の利用者が解いた）：前の利用者の登録の知らせも、登録の途中だったことも、別の利用者には出ない', async () => {
    const server = new Server()
    const reloadPage = vi.fn()
    render(<App reloadPage={reloadPage} />)
    await screen.findByRole('navigation', { name: '業務の行き先' })
    const answer = await send(server)
    await go('同一人物の疑いの一覧')
    press('ロック', screen.getByRole('banner'))
    await reauthenticate(server, another)
    await waitFor(() => expect(reloadPage).toHaveBeenCalledTimes(1))
    await answer.deliver(created('hanako'))
    // ページの読み込み直しの後
    cleanup()
    resetBoundUser()
    render(<App />)
    await screen.findByRole('navigation', { name: '業務の行き先' })
    await settle()
    expect(screen.getByRole('banner').textContent).toContain(another.displayName)
    expect(document.body.textContent).not.toMatch(/前の登録|登録の途中|ハナコ|0012399/)
  })

  it('結果が分かった知らせだけなら、解いた後に「入力した内容がありました」と書かない', async () => {
    const server = await start()
    const answer = await send(server)
    await go('同一人物の疑いの一覧')
    await answer.deliver(created('hanako'))
    await lockAndUnlock(server)
    expect(main().textContent).not.toContain('新しい患者の登録の途中で')
  })
})

// ───────── (5) 読み込み中に、行き先を押す ─────────

describe('#1539 画面の設計 (5)（HZ-007・患者の識別）：患者の読み込み中に押すと、共通の口を通らない行き先・いま出ている画面の押し直しでも、押した時点で読み込みをやめる', () => {
  const LOADING = '患者の基本情報を読み込んでいます'
  /** 太郎を開いて place へ移り、帯2の「同一人物の疑い」の相手（太朗）を読み込んでいる。 */
  const loading = async (server: Server, place: string | RegExp | null) => {
    await open('taro')
    if (place !== null) await go(place)
    const reading = held()
    server.detail = reading.reply
    press(`患者ID ${num7('jiro')}`, banner())
    await settleLeave()
    await reading.asked()
    expect(main().textContent).toContain(LOADING)
    return reading
  }
  const expectStopped = async (reading: Held) => {
    expect(main().textContent, '押した時点でやめていない').not.toContain(LOADING)
    await settle()
    const before = main().textContent
    await reading.deliver(json(detailOf('jiro')))
    expect(main().textContent).toBe(before)
    expect(banner().textContent).toContain(patients.taro.name)
    expect(screen.queryByRole('dialog')).toBeNull()
  }
  const places: (string | RegExp)[] = ['検査結果', '結果への対応', /^文書/, 'この患者の処方箋', '栄養指導', '過去の記録', '集計']
  it.each(places)('%s を出したまま相手を読み込み、同じ行き先をもう一度押す', async (place) => {
    const server = await start()
    const reading = await loading(server, place)
    press(place, nav())
    await expectStopped(reading)
  })

  it.each(['結果への対応', /^文書/, '栄養指導', /^未確認の結果/])('基本情報から %s へ移る', async (place) => {
    const server = await start()
    const reading = await loading(server, null)
    press(place, nav())
    await expectStopped(reading)
  })

  it('帯2の［アレルギー］から、いま出ている基本情報の節へ移る', async () => {
    const server = await start()
    const reading = await loading(server, null)
    await waitFor(() => button(/^アレルギー：未確認/, banner()))
    press(/^アレルギー：未確認/, banner())
    await expectStopped(reading)
  })

  it('確かめの口を通らずに画面を替える操作（集計から一覧へ）でも、移った先が後から替わらない', async () => {
    const server = await start()
    const reading = await loading(server, '集計')
    press('集計から一覧へ')
    await expectStopped(reading)
    expect(shownHeading()).toBe('集計から開いた一覧')
  })

  it('ログアウトの確かめを出している間も、相手の患者に替わらない', async () => {
    const server = await start()
    const reading = await loading(server, null)
    press('住所・電話番号を変更する')
    type('住所', '架空県架空市書きかけ1-2-3')
    press('ログアウト', screen.getByRole('banner'))
    await reading.deliver(json(detailOf('jiro')))
    press('この画面に残る', leaveDialog()!)
    expect(banner().textContent).toContain(patients.taro.name)
    expect((screen.getByLabelText('住所') as HTMLInputElement).value).toBe('架空県架空市書きかけ1-2-3')
  })
})

// ───────── 読み込み中に、別の患者を押す（確かめの窓が出る） ─────────

describe('#1539 受入条件1(b)・2（HZ-007・患者の識別）：読み込み中に別の患者を押し、離れる前の確かめで［この画面に残る］を選んだら、どちらの患者も開かず、元の患者と書きかけが残る', () => {
  const TYPED = '架空県架空市書きかけ1-2-3'
  const address = () => (screen.getByLabelText('住所') as HTMLInputElement).value
  const expectTaro = () => {
    expect(banner().textContent).toContain(patients.taro.name)
    expect(banner().textContent).not.toContain('切り替えました')
    expect(shownHeading()).toContain(num7('taro'))
    expect(address()).toBe(TYPED)
  }
  /** 太郎の住所を書きかけて太朗を読み込み、続けて直美を押した。確かめの窓が出ている。 */
  const pressedNext = async (server: Server) => {
    await open('taro')
    press('住所・電話番号を変更する')
    type('住所', TYPED)
    const reading = held()
    server.detail = reading.reply
    press(`患者ID ${num7('jiro')}`, banner())
    await settleLeave()
    await reading.asked()
    press(`患者ID ${num7('naomi')}`, banner())
    expect(leaveDialog()!.textContent).toContain('太郎さんの画面を閉じて架空　直美さんを開きますか')
    return reading
  }

  const answers: Record<string, () => Answer> = {
    '200': () => json(detailOf('jiro')),
    '403（開く理由）': () => problem(403, 'access-reason-required'),
    '500': () => problem(500, 'internal-error'),
  }
  it.each(Object.keys(answers).flatMap((a) => [[a, '確かめの窓が出ている間'], [a, '［この画面に残る］の後']] as const))('先に押した患者の %s が、%sに届く', async (a, when) => {
    const server = await start()
    const reading = await pressedNext(server)
    const deliver = async () => {
      const before = document.body.textContent
      await reading.deliver(answers[a]!())
      expect(document.body.textContent).toBe(before)
      expectTaro()
    }
    if (when === '確かめの窓が出ている間') await deliver()
    press('この画面に残る', leaveDialog()!)
    await settle()
    if (when !== '確かめの窓が出ている間') await deliver()
    expect(screen.queryByRole('dialog')).toBeNull()
    expectTaro()
    expect(server.readsOf('naomi')).toBe(0)
  })

  it('対照：［入力を捨てて移る］を選んだら、後から押したほうだけが開く（先に押した患者の応答が後から届いても替わらない）', async () => {
    const server = await start()
    const reading = await pressedNext(server)
    server.detail = (k) => json(detailOf(k))
    press('入力を捨てて移る', leaveDialog()!)
    await waitFor(() => expect(banner().textContent).toContain(patients.naomi.name))
    await reading.deliver(json(detailOf('jiro')))
    expect(banner().textContent).toContain(patients.naomi.name)
    expect(shownHeading()).toContain(num7('naomi'))
  })
})
