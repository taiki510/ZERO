// #1643（リスクA：復元した環境の記録と、職員を入れる門・患者番号の門）の実装前の受入テストの、画面の分。実装より先に、実装者とは別に qa が書いた。
// 照らしたもの：#1643 の【画面の設計】（2〜5節、7節の E-1〜E-9）と、【画面の設計の確かめ】（architect。文と応答の形は、こちらを優先する）。
// 置いた前提：札は帯1（banner）の中の、文字そのものが名前のボタン。窓は共通の Dialog で、名前は見出しの文。サーバーの応答の形は architect の確かめの 1節。
// 1366×660 で全部が見えること（E-1・E-3・E-5・E-7 の大きさ）は web/e2e/recovery-gates.e2e.ts。サーバーが本当にこの応答を返すことは、tests/Zero.Api.Tests/Access/Issue1643*.cs。
// 架空のデータだけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import App from '../App'
import { parseSession, UnexpectedResponseError } from '../auth/session'
import { json, problem } from '../nextVisit/testkit'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 60000 })

// ───────── 文（画面の設計のとおり） ─────────

const NOT_OPEN = [
  'いまは、確かめを行う管理者だけがログインできます。この ZERO は、使い始める前の確かめが終わっていません。いつ使えるようになるかは、管理者に尋ねてください。',
  '確かめを行う管理者は、パスワードとワンタイムコードを入れ直してください。',
]
const CLOSED_ON_OPEN = [
  'いまは、新しい患者を登録できません。これまでに渡した患者番号の確かめが終わっていないためです。',
  '新しい患者は紙で受け付け、管理者に知らせてください。登録済みの患者の受付と診療は続けられます。',
]
const CLOSED_ON_SEND = [
  '登録していません。いまは新しい患者を登録できません。これまでに渡した患者番号の確かめが終わっていないためです。',
  'この患者は紙で受け付け、管理者に知らせてください。登録済みの患者の受付と診療は続けられます。',
  '入力は残っていますが、画面がロックされると消えます。紙に控えてください。登録できるようになったら、［登録する］を押してください。',
]
const RESTORED_TO = '2026-12-30T17:00:00Z' // 日本時間では翌日
const T_TEXT = '2026/12/31 02:00'
const OPEN_BADGE = `戻した環境：${T_TEXT} の時点`
const REVIEW_BADGE = '使い始める前の確かめ中'

// ───────── 偽のサーバー ─────────

type Json = Record<string, unknown>
type Call = { method: string; path: string; body: Json }
type Answer = () => Response | Promise<Response>

const reviewPermissions = ['access.admin', 'security_review.confirm', 'settings.read', 'settings.update', 'staff.approve', 'staff.manage', 'staff.read', 'staff.roles.read', 'staff.roles.update', 'user.credentials.update']
const clerkPermissions = ['patient.basic.read', 'patient.register', 'patient.register.view', 'patient.duplicate_flag', 'patient.duplicate_flag.view', 'appointment.manage', 'appointment.manage.view']
const sessionOf = (over: Json = {}): Json => ({
  userId: 'test-user-01', displayName: '試験 職員', staffId: 's-1', tenantCode: 'kakuu-01', roles: ['clerk'], permissions: clerkPermissions, idleTimeoutSeconds: 600, environment: null, ...over,
})
const open = { phase: 'open', restoredTo: RESTORED_TO }
const reviewing = (restoredTo: string | null, roles = ['admin']) => sessionOf({ roles, permissions: reviewPermissions, environment: { phase: 'reviewing', restoredTo } })

/** 要求の道ごとに答えを決める。決めていない道は、other の答え（既定は 404）。 */
class Server {
  calls: Call[] = []
  constructor(routes: Record<string, Answer>, other: Answer = () => json({}, 404)) {
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const call = { method: (init?.method ?? 'GET').toUpperCase(), path: String(input).split('?')[0]!, body: typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {} }
      this.calls.push(call)
      return (routes[`${call.method} ${call.path}`] ?? other)()
    }))
  }
  count = (method: string, path: string) => this.calls.filter((c) => c.method === method && c.path === path).length
}
const notOpen = () => problem(403, 'environment-not-open', { traceId: 'x' })
const notConfirmed = () => problem(409, 'patient-number-not-confirmed')
const registered = () => json({ patientId: 'p-9', patientNumber: '12407', demographicsVersionId: 'v-9', version: 1 }, 201)
const hanako = { patientId: 'p-1', patientNumber: '12365', name: '試験　花子', nameKana: 'シケン　ハナコ', birthDate: '1990-02-02', age: 36, sex: 'female' }
const candidates = () =>
  problem(409, 'duplicate-candidates', { candidates: [{ ...hanako, hasSameKana: true, hasActiveIdentityLink: false, lastVisitDate: null }], truncated: false, visitInfoAvailable: false })
const offline = () => Promise.reject(new TypeError('offline'))

beforeEach(() => {
  document.cookie = 'XSRF-TOKEN=kakuu-token-01; path=/'
})
afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.unstubAllGlobals()
  document.cookie = 'XSRF-TOKEN=; expires=Thu, 01 Jan 1970 00:00:00 GMT; path=/'
})

// ───────── 操作と照らし ─────────

const settle = () => act(async () => new Promise((r) => setTimeout(r, 20)))
const press = (b: HTMLElement) => {
  b.focus()
  fireEvent.click(b, { detail: 0 })
}
const type = (label: string, value: string) => fireEvent.change(screen.getByLabelText(label), { target: { value } })
const squash = (text: string | null) => (text ?? '').replace(/\s+/g, '')
/** 段落の全部が、この順に入っている（要素の切れ目と空白によらない）。 */
const expectText = (el: HTMLElement | null, paragraphs: readonly string[], where: string) => {
  expect(el, where).not.toBeNull()
  expect(squash(el!.textContent), where).toContain(squash(paragraphs.join('')))
}
const noticesWith = (part: string) => [...document.querySelectorAll<HTMLElement>('[data-kind]')].filter((n) => squash(n.textContent).includes(squash(part)))
const nav = () => screen.findByRole('navigation', { name: '業務の行き先' })
const header = () => screen.findByRole('banner')
const start = async (session: Json, routes: Record<string, Answer> = {}, other?: Answer) => {
  const server = new Server({ 'GET /api/auth/session': () => json(session), 'GET /api/patients/registration-status': () => json({ accepting: true }), 'POST /api/patients/search': () => json({ results: [], truncated: false }), ...routes }, other)
  render(<App />)
  await nav()
  await settle()
  return server
}

describe('#1643 E-2 門が閉じているときのログインの知らせ（画面の設計 2節）', () => {
  it('ログイン画面：403 environment-not-open で、注意の知らせに理由の2段落だけを出し、パスワードの欄へ戻す。「サーバーに接続できませんでした」も「時間をおいて」も出ない', async () => {
    new Server({ 'GET /api/auth/session': () => new Response('', { status: 401 }), 'POST /api/auth/login': notOpen })
    render(<App />)
    await screen.findByRole('form', { name: 'ログイン' })
    // T に生きていたセッションでの再読み込み（サーバーは 401）も、知らせのないログイン画面
    expect(document.querySelectorAll('[data-kind]')).toHaveLength(0)
    for (const [label, value] of [['医療機関コード', 'kakuu-01'], ['利用者ID', 'test-user-01'], ['パスワード', 'Kakuu-Pass-1643'], ['ワンタイムコード', '123456']] as const) type(label, value)

    press(screen.getByRole('button', { name: 'ログイン' }))

    await waitFor(() => expect(noticesWith(NOT_OPEN[0]!)).toHaveLength(1))
    const notice = noticesWith(NOT_OPEN[0]!)[0]!
    expect(notice.dataset.kind).toBe('warning') // 入力の誤りではない
    expectText(notice, NOT_OPEN, '理由の2段落')
    expect(document.querySelectorAll('[data-kind]')).toHaveLength(1)
    expect(document.body.textContent).not.toMatch(/サーバーに接続できませんでした|時間をおいて|セッションが終了|バックアップ|復元/)
    await waitFor(() => expect(document.activeElement).toBe(screen.getByLabelText('パスワード')))
    expect((screen.getByLabelText('パスワード') as HTMLInputElement).value).toBe('')
    expect((screen.getByLabelText('利用者ID') as HTMLInputElement).value).toBe('test-user-01')
  })

  it('ロック画面：再認証の 403 でも同じ2段落を出し、ロック画面のまま、パスワードの欄へ戻す', async () => {
    new Server({ 'GET /api/auth/session': () => json({ locked: true, userId: 'test-user-01', tenantCode: 'kakuu-01' }), 'POST /api/auth/login': notOpen })
    render(<App />)
    const lock = await screen.findByRole('dialog', { name: '画面ロック' })
    type('パスワード', 'Kakuu-Pass-1643')
    type('ワンタイムコード', '123456')

    press(screen.getByRole('button', { name: '再認証' }))

    await waitFor(() => expect(noticesWith(NOT_OPEN[0]!)).toHaveLength(1))
    expectText(noticesWith(NOT_OPEN[0]!)[0]!, NOT_OPEN, '理由の2段落')
    expect(noticesWith(NOT_OPEN[0]!)[0]!.dataset.kind).toBe('warning')
    expect(lock.isConnected).toBe(true)
    expect(document.body.textContent).not.toMatch(/サーバーに接続できませんでした|時間をおいて/)
    await waitFor(() => expect(document.activeElement).toBe(screen.getByLabelText('パスワード')))
  })

  it('ほかの 403（新しいパスワードを決める）は、今までどおり新しいパスワードの画面へ進む', async () => {
    new Server({ 'GET /api/auth/session': () => new Response('', { status: 401 }), 'POST /api/auth/login': () => json({ passwordChangeRequired: true, userId: 'test-user-01', tenantCode: 'kakuu-01' }, 403) })
    render(<App />)
    await screen.findByRole('form', { name: 'ログイン' })
    for (const [label, value] of [['利用者ID', 'test-user-01'], ['パスワード', 'Kakuu-Pass-1643'], ['ワンタイムコード', '123456']] as const) type(label, value)
    press(screen.getByRole('button', { name: 'ログイン' }))
    expect(await screen.findByLabelText('新しいパスワード')).toBeTruthy()
    expect(noticesWith(NOT_OPEN[0]!)).toHaveLength(0)
  })
})

describe('#1643 セッションの応答の environment（architect の確かめ 頼み4）', () => {
  it('null・reviewing（T あり・不明）・open（T あり）を受け取る', () => {
    for (const environment of [null, { phase: 'reviewing', restoredTo: RESTORED_TO }, { phase: 'reviewing', restoredTo: null }, open]) {
      expect((parseSession(sessionOf({ environment })) as unknown as Json).environment).toEqual(environment)
    }
  })

  it.each([
    ['項目がない', undefined],
    ['知らない段', { phase: 'closed', restoredTo: RESTORED_TO }],
    ['開いているのに T がない', { phase: 'open', restoredTo: null }],
    ['T の項目がない', { phase: 'reviewing' }],
    ['T が時刻でない', { phase: 'open', restoredTo: 'きのう' }],
    ['形が違う', 'open'],
  ])('%s応答は誤りにする（黙って札を消さない）', (_, environment) => {
    const answer = sessionOf({ environment })
    if (environment === undefined) delete answer.environment
    expect(() => parseSession(answer)).toThrow(UnexpectedResponseError)
  })
})

describe('#1643 E-3・E-5 BR-19（画面の分）戻した環境の札と窓（画面の設計 3節）', () => {
  it.each(['physician', 'nurse', 'dietitian', 'clerk', 'admin'])('%s：帯1に、日本時間の T の入った札が出る。始めからの環境（null）では出ない', async (role) => {
    await start(sessionOf({ roles: [role], environment: open }))
    expect(within(await header()).getByRole('button', { name: OPEN_BADGE })).toBeTruthy()
    expect(screen.queryByRole('dialog')).toBeNull() // 窓は自動で開かない
    cleanup()
    await start(sessionOf({ roles: [role], environment: null }))
    expect((await header()).textContent).not.toContain('戻した環境')
    expect((await header()).textContent).not.toContain(REVIEW_BADGE)
  })

  it('札を押すと説明の窓が開き、操作は［閉じる］だけ。登録の書きかけは残り、閉じると札にフォーカスが戻る', async () => {
    await start(sessionOf({ environment: open }))
    press(within(await nav()).getByRole('button', { name: '新しい患者を登録する' }))
    await screen.findByLabelText('氏名（漢字またはアルファベット）*')
    type('氏名（漢字またはアルファベット）*', '架空 直美')
    const badge = within(await header()).getByRole('button', { name: OPEN_BADGE })

    press(badge)

    const dialog = await screen.findByRole('dialog', { name: '戻した環境について' })
    expectText(dialog, [
      `この ZERO は、${T_TEXT} の時点の内容に戻した環境です。`,
      'この時刻より後に入れた内容は、戻したときに失われました。記録、処方、アレルギー、検査結果、予約、患者の登録などです。見えるのは、その後に入れ直したものだけです。',
      'この時刻より後に直した内容は、直す前に戻りました。取消した記録や処方、中止した薬、取り消した検査結果の結び付けが、有効なものとして見えることがあります。',
      'この時刻より後に渡した処方箋は、まだ刷っていないように見えます。',
      'この時刻より後の受診があった患者は、紙の控えも確かめてください。控えの場所は、管理者に尋ねてください。',
    ], '窓の文')
    expect(within(dialog).getAllByRole('button').map((b) => b.textContent)).toEqual(['閉じる'])
    press(within(dialog).getByRole('button', { name: '閉じる' }))
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    await waitFor(() => expect(document.activeElement).toBe(badge))
    expect((screen.getByLabelText('氏名（漢字またはアルファベット）*') as HTMLInputElement).value).toBe('架空 直美')
  })
})

describe('#1643 E-5・E-6 見直し中の管理者の画面（画面の設計 4節、architect の確かめ 2節）', () => {
  /** 通す口の一覧（architect の確かめ 頼み3）と、認証なしの口。 */
  const allowed = /^\/api\/(auth\/(session|login|logout|lock|activity|password|notices(\/(ack|count))?|second-factor\/[^/]+)|system\/status|admin\/(staff(\/.*)?|staff-changes(\/.*)?|approval-policy|privileges(\/export)?|users\/[^/]+\/(password-reset|unlock))|settings(\/.*)?)$/

  it.each([
    ['管理者だけの人、T あり', ['admin'], RESTORED_TO],
    ['管理者だけの人、T 不明', ['admin'], null],
    ['医師を兼ねる人、T あり', ['admin', 'physician'], RESTORED_TO],
    ['医師を兼ねる人、T 不明', ['admin', 'physician'], null],
  ])('%s：「職員の管理」から始まり、左の列は決めた4つだけで、使えない口を読みに行かない', async (_, roles, restoredTo) => {
    const server = await start(reviewing(restoredTo, roles), {
      'GET /api/patients/registration-status': notOpen, 'POST /api/patients/search': notOpen,
      // 応答の形は UserNotices.cs・StaffChanges.cs の本物と同じ（staff-administration.md 6.2・6.5）
      'GET /api/auth/notices/count': () => json({ unacknowledged: 0, pendingApprovals: 2 }),
      'GET /api/admin/staff-changes': () => json({ changes: [], selfApproval: false }),
    }, notOpen)

    await waitFor(() => expect(screen.getByRole('heading', { level: 1 }).textContent).toContain('職員の管理'))
    // 「申請」には承認待ちの件数が付く（staff-administration.md 20.2。0件でも、読めないときも文が付くので、読めた数で照らす）
    const column = await nav()
    await waitFor(() => expect(within(column).getAllByRole('button').map((b) => squash(b.textContent))).toEqual(['職員の管理', '申請（承認待ち2件）', '管理者権限の一覧', '安全設定の確かめ']))
    fireEvent.keyDown(document.body, { key: 'F2' }) // 患者を探す操作は効かない
    await settle()
    expect(screen.getByRole('heading', { level: 1 }).textContent).toContain('職員の管理')
    expect(screen.queryByRole('button', { name: 'システムの状態' })).toBeNull()
    expect(screen.getByRole('button', { name: /自分のアカウント/ })).toBeTruthy()
    expect(server.calls.filter((c) => !allowed.test(c.path)).map((c) => `${c.method} ${c.path}`), '見直し中に使えない口を読んだ').toEqual([])
    expect(within(await header()).getByRole('button', { name: REVIEW_BADGE })).toBeTruthy()
    expect((await header()).textContent).not.toContain(T_TEXT) // T は窓に出す
  })

  const steps = (since: string) => [
    `${since}行った職員の変更は、元に戻っています。無効・利用停止、職種の変更、パスワードと認証アプリの鍵の再設定です。後から登録した職員は、いなくなっています。画面では見分けられません。人事の記録などと照らして、［職員の管理］で直してください。`,
    '直せない職種があるときは、その職員の利用を停止してください。1人でできます。承認できる管理者がそろってから、職種を直して停止を解除します。管理者が1人だけのときは、運用者に伝えてください。運用者の操作で、1人でも直せるようになります。',
  ]
  const lead = 'いまは、職員と権限の見直しだけができます。患者の画面は開けません。ほかの職員はログインできません。'
  const last = '済んだら、ZERO を動かしている運用者に伝えてください。運用者の操作で、全員がログインできるようになります。この画面も終わり、ログインし直します。'
  const blocked = 'この状態では、運用者も始める操作ができません。先に運用者に伝えてください。'
  it.each([
    ['T あり', RESTORED_TO, [lead, `戻した時点：${T_TEXT}`, ...steps('この時刻より後に'), last]],
    ['T 不明', null, [lead, '戻した時点：分かっていません', ...steps('戻した時点より後に'), blocked, last]],
  ])('札の窓「使い始める前の確かめ」：%s', async (_, restoredTo, paragraphs) => {
    await start(reviewing(restoredTo), {}, notOpen)
    press(within(await header()).getByRole('button', { name: REVIEW_BADGE }))
    const dialog = await screen.findByRole('dialog', { name: '使い始める前の確かめ' })
    // 番号（1・2・3）が文字で入っていてもよいように、段落ごとに、この順で照らす
    let rest = squash(dialog.textContent)
    for (const text of paragraphs as string[]) {
      expect(rest, `窓の文：${text}`).toContain(squash(text))
      rest = rest.slice(rest.indexOf(squash(text)) + squash(text).length)
    }
    if (restoredTo !== null) expect(squash(dialog.textContent)).not.toContain(squash(blocked))
    expect(within(dialog).getAllByRole('button').map((b) => b.textContent)).toEqual(['閉じる'])
  })
})

describe('#1643 E-7・E-8・E-9 患者の登録の止まり（画面の設計 5節）', () => {
  const NAME = '氏名（漢字またはアルファベット）*'
  const KANA = '氏名（カナ）*'
  const BIRTH = '生年月日*'
  const typed = { [NAME]: '試験 花子', [KANA]: 'シケン ハナコ', [BIRTH]: '19900202', 住所: '架空県架空市花見台9-8-7' }
  const openScreen = async () => {
    press(within(await nav()).getByRole('button', { name: '新しい患者を登録する' }))
    await screen.findByLabelText(NAME)
    await settle()
  }
  const fill = () => {
    for (const [label, value] of Object.entries(typed)) type(label, value)
    fireEvent.click(screen.getByRole('radio', { name: '女' }))
  }
  const submit = () => screen.getByRole('button', { name: '登録する' }) as HTMLButtonElement
  /** 409 の後：知らせは1つ、注意の形。入力は全部残り、［登録する］が押せる。 */
  const expectStopped = async (where: string) => {
    await waitFor(() => expect(noticesWith(CLOSED_ON_SEND[0]!), where).toHaveLength(1))
    expectText(noticesWith(CLOSED_ON_SEND[0]!)[0]!, CLOSED_ON_SEND, where)
    expect(noticesWith(CLOSED_ON_SEND[0]!)[0]!.dataset.kind).toBe('warning')
    expect(noticesWith('新しい患者を登録できません'), `${where}：同じ知らせが2つ並ぶ`).toHaveLength(1)
    expect(document.body.textContent).not.toMatch(/登録できたかどうか確かめられませんでした|時間をおいて/)
    for (const [label, value] of Object.entries(typed)) expect(squash((screen.getByLabelText(label) as HTMLInputElement).value), `${where}：${label}`).toBe(squash(value))
    expect((screen.getByRole('radio', { name: '女' }) as HTMLInputElement).checked).toBe(true)
    expect(submit().disabled).toBe(false)
  }

  it('E-7：画面を開いた時点で止まりが分かり、欄も［登録する］も止めない。読むのは開いたときの1回', async () => {
    const server = await start(sessionOf(), { 'GET /api/patients/registration-status': () => json({ accepting: false }) })
    await openScreen()
    await waitFor(() => expect(noticesWith(CLOSED_ON_OPEN[0]!)).toHaveLength(1))
    expectText(noticesWith(CLOSED_ON_OPEN[0]!)[0]!, CLOSED_ON_OPEN, '開いたときの文')
    expect(noticesWith(CLOSED_ON_OPEN[0]!)[0]!.dataset.kind).toBe('warning')
    fill()
    await settle()
    expect(submit().disabled).toBe(false)
    expect(server.count('GET', '/api/patients/registration-status')).toBe(1)
  })

  it.each([
    ['登録できるとき', () => json({ accepting: true })],
    ['読めないとき（500）', () => json({}, 500)],
    ['読めないとき（通信が切れた）', offline],
  ] as [string, Answer][])('%sは、開いた時点では何も出さない', async (_, status) => {
    await start(sessionOf(), { 'GET /api/patients/registration-status': status })
    await openScreen()
    await settle()
    expect(screen.getByRole('main').querySelectorAll('[data-kind]')).toHaveLength(0)
  })

  it('E-7・E-8：409 の後は知らせが置き換わり、入力が残る。門が開いた後、入力したまま［登録する］で登録できる', async () => {
    let accepting = false
    const server = await start(sessionOf(), { 'GET /api/patients/registration-status': () => json({ accepting: false }), 'POST /api/patients': () => (accepting ? registered() : notConfirmed()) })
    await openScreen()
    fill()
    press(submit())
    await expectStopped('409 の後')
    expect(document.activeElement).toBe(submit())

    accepting = true
    press(submit())
    await waitFor(() => expect(server.calls.some((c) => c.method === 'GET' && c.path === '/api/patients/p-9'), '登録した患者を開きに行く').toBe(true))
    const [first, second] = server.calls.filter((c) => c.method === 'POST' && c.path === '/api/patients')
    expect({ ...second!.body, requestId: '' }).toEqual({ ...first!.body, requestId: '' })
    expect(noticesWith(CLOSED_ON_SEND[0]!)).toHaveLength(0)
  })

  it('E-7：［別人として登録する］で 409 になったら、入力に戻って同じ知らせを出し、氏名の欄にフォーカスを置く', async () => {
    const answers: Answer[] = [candidates, notConfirmed]
    await start(sessionOf(), { 'POST /api/patients': () => answers.shift()!() })
    await openScreen()
    fill()
    press(submit())
    press(await screen.findByRole('button', { name: '別人として登録する' }))
    await expectStopped('候補を見た後の 409')
    expect(screen.queryByRole('button', { name: '別人として登録する' })).toBeNull()
    await waitFor(() => expect(document.activeElement).toBe(screen.getByLabelText(NAME)))
  })

  it('E-9：結果が分からない後の送り直しが 409 なら、登録していないと言い切り、入力に戻す。登録済みなら（200）その患者を開く', async () => {
    const answers: Answer[] = [offline, notConfirmed]
    const server = await start(sessionOf(), { 'POST /api/patients': () => answers.shift()!() })
    await openScreen()
    fill()
    press(submit())
    press(await screen.findByRole('button', { name: '登録されたか確かめる' }))
    await expectStopped('確かめ直しの 409')
    expect(screen.queryByRole('button', { name: '登録されたか確かめる' })).toBeNull()

    // 門が閉じていても、登録済みだったときは、前の結果（200）で開く
    answers.push(offline, () => json({ patientId: 'p-9', patientNumber: '12407', demographicsVersionId: 'v-9', version: 1 }))
    press(submit())
    press(await screen.findByRole('button', { name: '登録されたか確かめる' }))
    await waitFor(() => expect(server.calls.some((c) => c.method === 'GET' && c.path === '/api/patients/p-9')).toBe(true))
    expect(noticesWith(CLOSED_ON_SEND[0]!)).toHaveLength(0)
  })

  it('E-9：画面を離れた後に 409 が届いたら、送った時刻で名指しして、登録していないことと紙での受け付けを知らせる。「もう一度入れて」とは言わない', async () => {
    let deliver: (r: Response) => void = () => {}
    await start(sessionOf(), { 'POST /api/patients': () => new Promise<Response>((resolve) => (deliver = resolve)) })
    await openScreen()
    fill()
    press(submit())
    await settle()
    press(within(await nav()).getByRole('button', { name: /^患者を探す/ }))
    const leave = await screen.findByRole('dialog', { name: '画面を移る前に確かめてください' })
    press(within(leave).getByRole('button', { name: '入力を捨てて移る' }))
    await waitFor(() => expect(noticesWith('に送った前の登録の結果を待っています')).toHaveLength(1))

    await act(async () => deliver(notConfirmed()))

    await waitFor(() => expect(noticesWith('に送った前の登録は、していません')).toHaveLength(1))
    const text = squash(noticesWith('に送った前の登録は、していません')[0]!.textContent)
    expect(text).toMatch(/\d{2}:\d{2}に送った前の登録は、していません。いまは新しい患者を登録できないためです。入力は残っていません。紙で受け付け、管理者に知らせてください。/)
    expect(text).not.toMatch(/もう一度入れて|花子|ハナコ/)
    expect(noticesWith('結果を待っています')).toHaveLength(0)
  })
})
