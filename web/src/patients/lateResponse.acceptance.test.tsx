// #1539（リスクA：患者と記録の同一性）の実装前の受入テスト。患者の登録の送信中・患者の読み込み中に画面を移ったら、後から届いた応答で、移った先が患者の画面に替わらないこと（HZ-007）。
// 実装より先に、実装者とは別に qa が書いた。照らしたもの：#1539 の受入条件と2つのコメント、PR #1537 のコードのレビュー E1（3つの形）と臨床安全のレビュー、patients-ui.md 2.2・4.2〜4.4節、ui-guidelines.md の UI-6-12（守る）、hazards.md の HZ-007・HZ-003、#1539 の【画面の設計】のコメント（下の「画面の設計 (1)」〜「(5)」）。
// 知らせの文は【画面の設計】(3)・(4) のとおり。文の全体を照らすのは「結果が分からない」だけで、登録できたことは「登録」と患者ID が移った先で操作せずに読めれば（role が status か alert）通る。ほかの行の文と、置き場・消えるときは、実装のPRの試験で確かめる。
// 照らし合わせの段と、候補の患者の読み込みは compareKept.acceptance.test.tsx（#1510）。ここは、段と関係のない患者の読み込みと、登録の応答を見る。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import App from '../App'
import type { Session } from '../auth/session'
import { json, problem } from '../nextVisit/testkit'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 60000 })

type Json = Record<string, unknown>

// ───────── 架空の患者と、登録に来た2人 ─────────

const patients = {
  /** 花子と同じ読み・生年月日の、既にいる患者（花子の登録の重複の候補）。 */
  hanakoKnown: { patientId: 'p-1', patientNumber: '12365', name: '試験　花子', nameKana: 'シケン　ハナコ', birthDate: '1990-02-02', age: 36, sex: 'female' },
  hanakoAlike: { patientId: 'p-2', patientNumber: '12373', name: '試験　華子', nameKana: 'シケン　ハナコ', birthDate: '1990-02-02', age: 36, sex: 'female' },
  taro: { patientId: 'p-3', patientNumber: '12340', name: '試験　太郎', nameKana: 'シケン　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male' },
  taroAlike: { patientId: 'p-4', patientNumber: '12357', name: '試験　太朗', nameKana: 'シケン　タロウ', birthDate: '1975-05-05', age: 51, sex: 'male' },
  /** 直美と同じ読み・生年月日の、既にいる患者（直美の登録の重複の候補）。 */
  naomiKnown: { patientId: 'p-5', patientNumber: '12381', name: '架空　直美', nameKana: 'カクウ　ナオミ', birthDate: '1966-06-06', age: 60, sex: 'female' },
  /** 登録できた2人。 */
  naomiNew: { patientId: 'p-7', patientNumber: '12399', name: '架空　直美', nameKana: 'カクウ　ナオミ', birthDate: '1966-06-06', age: 60, sex: 'female' },
  hanakoNew: { patientId: 'p-9', patientNumber: '12407', name: '試験　花子', nameKana: 'シケン　ハナコ', birthDate: '1990-02-02', age: 36, sex: 'female' },
} as const
type Key = keyof typeof patients
const keys = Object.keys(patients) as Key[]
const num7 = (k: Key) => patients[k].patientNumber.padStart(7, '0')

/** 登録に来た人。先に花子の登録を送り、次に直美を登録する。 */
const people = {
  hanako: { name: '試験 花子', kana: 'シケン ハナコ', birth: '19900202', address: '架空県架空市花見台9-8-7', candidates: ['hanakoKnown', 'hanakoAlike'], registered: 'hanakoNew' },
  naomi: { name: '架空 直美', kana: 'カクウ ナオミ', birth: '19660606', address: '架空県架空市波止場5-4-3', candidates: ['naomiKnown'], registered: 'naomiNew' },
} as const satisfies Record<string, { name: string; kana: string; birth: string; address: string; candidates: readonly Key[]; registered: Key }>
type Person = keyof typeof people

const staff = { staffId: 's-1', displayName: '試験 医師' }
const at = '2026-12-01T00:00:00Z'
const session: Session = {
  userId: 'doctor-01', tenantCode: 'kakuu-01', displayName: '試験 職員', roles: ['physician'], idleTimeoutSeconds: 600, environment: null,
  permissions: [
    'patient.basic.read', 'patient.register', 'patient.register.view', 'patient.duplicate_flag', 'patient.duplicate_flag.view', 'appointment.manage.view', 'appointment.manage', 'record.history.read', 'record.history.read.view', 'lab_result.confirm.view',
  ],
}

// ───────── 偽のサーバー ─────────

type Call = { method: string; url: string; body: Json }
type Answer = Response | Promise<Response>
type Held = { asked: () => Promise<void>; deliver: (answer?: (call: Call) => Answer, more?: 'まだ止める') => Promise<void>; stop: () => void }

class Server {
  calls: Call[] = []
  /** 重複の候補がいる人（1回目の［登録する］に 409 で答える）。 */
  duplicates = new Set<Person>()
  /** 「同一人物の疑い」の相手（帯2から直接開ける）。 */
  linked = new Map<Key, Key>()
  private locked = false
  private addresses = new Map<Key, string>()
  private versions = new Map<Key, number>()
  private holds: { match: (c: Call) => boolean; waiting: { call: Call; resolve: (r: Answer) => void }[] }[] = []

  constructor() {
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const call: Call = { method: init?.method ?? 'GET', url: String(input), body: typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {} }
      this.calls.push(call)
      const hold = this.holds.find((h) => h.match(call))
      if (hold === undefined) return this.answer(call)
      return new Promise<Response>((resolve) => void hold.waiting.push({ call, resolve }))
    }))
  }
  answer(call: Call): Response {
    const { method, url, body } = call
    if (url === '/api/auth/session') return json(this.locked ? { locked: true, userId: session.userId, tenantCode: session.tenantCode } : session)
    if (url === '/api/auth/lock') this.locked = true
    if (url === '/api/auth/login') {
      this.locked = false
      return json(session)
    }
    if (url.startsWith('/api/auth/')) return new Response(null, { status: 204 })
    if (this.locked) return problem(403, 'session-locked')
    if (url === '/api/patients/search') return json({ results: keys.filter((k) => Number(body.patientNumber) === Number(patients[k].patientNumber)).map((k) => this.identity(k)), truncated: false })
    if (url === '/api/patients' && method === 'POST') return this.register(call)
    if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
    if (url === '/api/reception/options') return json({ departments: [{ id: 'dep-1', code: '01', name: '内科' }], physicians: [] })
    if (url === '/api/lab-reviews/pending/count') return json({ mine: 0, all: 0, reviewerInactive: 0, unlinkNotices: 0, blockedCorrectionNotices: 0 })
    if (url === '/api/lab-reviews/pending?scope=mine') return json({ totalCount: 0, urgentCount: 0, highlightAfterDays: null, highlightAfterDaysSource: 'default', unlinkNotices: [], blockedCorrectionNotices: [], items: [] })
    const lab = /^\/api\/patients\/(p-\d)\/lab-results$/.exec(url)
    if (lab !== null) return json({ patientId: lab[1], pendingCount: 0, series: [], reports: [] })
    const saved = /^\/api\/patients\/(p-\d)\/demographics-versions$/.exec(url)
    if (saved !== null && method === 'POST') {
      const k = byId(saved[1]!)
      this.addresses.set(k, body.address as string)
      this.versions.set(k, (this.versions.get(k) ?? 1) + 1)
      return json({ versionId: this.version(k), version: this.versions.get(k), sameKanaAndBirthDatePatientCount: null }, 201)
    }
    const read = /^\/api\/patients\/(p-\d)(\?.*)?$/.exec(url)
    return read !== null && method === 'GET' ? json(this.detail(byId(read[1]!))) : json({}, 404)
  }
  register({ body }: Call): Response {
    const who = (Object.keys(people) as Person[]).find((p) => people[p].kana === body.nameKana)!
    if (this.duplicates.has(who) && body.duplicateDecision === undefined) return duplicate(who)
    const k = people[who].registered
    return json({ patientId: patients[k].patientId, patientNumber: patients[k].patientNumber, demographicsVersionId: this.version(k), version: 1 }, 201)
  }
  /** match に合う要求の応答を、届けるまで止める。 */
  hold(match: (c: Call) => boolean): Held {
    const hold: (typeof this.holds)[number] = { match, waiting: [] }
    this.holds.push(hold)
    const stop = () => void (this.holds = this.holds.filter((h) => h !== hold))
    return {
      stop,
      asked: () => waitFor(() => expect(hold.waiting, '止める要求が、まだ送られていない').not.toHaveLength(0)),
      deliver: async (answer = (c) => this.answer(c), more) => {
        if (more === undefined) stop()
        expect(hold.waiting, '届ける応答がない（場面を作れていない）').not.toHaveLength(0)
        await act(async () => hold.waiting.splice(0).forEach(({ call, resolve }) => resolve(answer(call))))
        await settle()
      },
    }
  }
  holdRegistration = () => this.hold((c) => c.method === 'POST' && c.url === '/api/patients')
  holdRead = (k: Key) => this.hold((c) => c.method === 'GET' && byUrl(c.url) === k)
  registrations = (who: Person) => this.calls.filter((c) => c.method === 'POST' && c.url === '/api/patients' && c.body.nameKana === people[who].kana)
  /** 患者の記録への書き込み：書き込んだ患者と、住所。 */
  get writes() {
    return this.calls.filter((c) => c.method !== 'GET' && /^\/api\/patients\/p-/.test(c.url)).map((c) => [byId(c.url.split('/')[3]!), c.body.address])
  }
  identity = (k: Key): Json => ({ ...patients[k], hasSameKana: false, hasActiveIdentityLink: false })
  private version = (k: Key) => `v-${patients[k].patientId}-${this.versions.get(k) ?? 1}`
  private detail(k: Key): Json {
    const other = this.linked.get(k)
    return {
      ...this.identity(k), hasActiveIdentityLink: other !== undefined, demographicsVersion: { versionId: this.version(k), version: this.versions.get(k) ?? 1, changeKind: 'registration', recordedAt: at, recordedBy: staff }, postalCode: null,
      address: this.addresses.get(k) ?? '架空県架空市本町1-1-1', phone: null, registeredAt: at, registeredBy: staff, pendingCorrectionReview: false, versions: [], identityLinkHistory: [],
      identityLinks: other === undefined ? [] : [{ linkId: 'l-1', otherPatient: patients[other], reason: '架空の理由', createdAt: at, createdBy: staff, removal: null }],
    }
  }
}
const byId = (id: string) => keys.find((k) => patients[k].patientId === id)!
const byUrl = (url: string) => keys.find((k) => new RegExp(`^/api/patients/${patients[k].patientId}(\\?.*)?$`).test(url))
const duplicate = (who: Person) =>
  problem(409, 'duplicate-candidates', { candidates: people[who].candidates.map((k) => ({ ...patients[k], hasSameKana: true, hasActiveIdentityLink: false, lastVisitDate: null })), truncated: false, visitInfoAvailable: false })
const offline = () => Promise.reject(new TypeError('offline'))

// ───────── 画面の操作 ─────────

const NAME = '氏名（漢字またはアルファベット）*'
const DISTINCT = '別人として登録する'
const settle = () => act(async () => new Promise((r) => setTimeout(r, 20)))
const button = (name: string | RegExp, scope: HTMLElement = document.body) => within(scope).getByRole('button', { name })
/** detail 0 はキーボードの押し（候補の一覧が出た直後の1秒も受ける。#820）。 */
const press = (b: HTMLElement, detail = 1) => {
  b.focus()
  fireEvent.click(b, { detail })
}
/** 欄にフォーカスを置いて打つ（後でフォーカスが奪われていないかも照らすため）。 */
const type = (label: string, value: string) => {
  const field = screen.getByLabelText(label)
  field.focus()
  fireEvent.change(field, { target: { value } })
}
const main = () => screen.getByRole('main')
const nav = () => screen.findByRole('navigation', { name: '業務の行き先' })
const banner = () => screen.getByRole('region', { name: '開いている患者' })
const leaveDialog = () => screen.queryByRole('dialog', { name: '画面を移る前に確かめてください' })
const comparing = () => screen.queryByRole('region', { name: /登録の途中です/ })
const discardIfAsked = async () => {
  if (leaveDialog() !== null) press(button('入力を捨てて移る', leaveDialog()!))
  await settle()
  expect(leaveDialog()).toBeNull()
}
const go = async (name: string | RegExp) => {
  press(within(await nav()).getByRole('button', { name }))
  await discardIfAsked()
}
const start = async () => {
  const server = new Server()
  render(<App />)
  await nav()
  await settle()
  return server
}
async function fill(who: Person): Promise<void> {
  const { name, kana, birth, address } = people[who]
  await go('新しい患者を登録する')
  await screen.findByLabelText(NAME)
  type(NAME, name)
  type('氏名（カナ）*', kana)
  type('生年月日*', birth)
  fireEvent.click(screen.getByRole('radio', { name: '女' }))
  type('住所', address)
}
/** 花子の登録を送り、応答を待っている。decided なら、候補を見たうえで［別人として登録する］で送ったところ。 */
async function sendHanako(server: Server, decided = false): Promise<Held> {
  if (decided) server.duplicates.add('hanako')
  await fill('hanako')
  let held = server.holdRegistration()
  press(button('登録する'))
  await held.asked()
  if (decided) {
    await held.deliver()
    held = server.holdRegistration()
    press(await screen.findByRole('button', { name: DISTINCT }), 0)
    await held.asked()
  }
  expect(main().textContent, '送っている間').toContain('登録しています')
  // 止めるのはこの1件だけ（次の人の送信は止めない）
  held.stop()
  return held
}
/** 患者を探して行を開く。開き終わるのは待たない。 */
async function pressRow(k: Key): Promise<void> {
  await go(/患者を探す/)
  fireEvent.change(await screen.findByLabelText('患者ID'), { target: { value: patients[k].patientNumber } })
  press(button('探す'))
  fireEvent.keyDown(await screen.findByRole('row', { name: new RegExp(num7(k)) }), { key: 'Enter' })
}
async function open(k: Key): Promise<void> {
  await pressRow(k)
  await expectOpen(k, `${k} を開いた`)
}
const WRITING = '架空県架空市書きかけ1-2-3'
async function startWriting(address = WRITING): Promise<void> {
  press(await screen.findByRole('button', { name: '住所・電話番号を変更する' }))
  await screen.findByRole('button', { name: '保存する' })
  type('住所', address)
}
/** 書きかけを保存し、k にだけ入ったことを照らす。 */
async function saveWriting(server: Server, k: Key, address = WRITING): Promise<void> {
  const before = server.writes
  press(button('保存する'))
  await waitFor(() => expect(server.writes).toHaveLength(before.length + 1))
  await waitFor(() => expect(screen.queryByRole('button', { name: '保存する' })).toBeNull())
  expect(server.writes).toEqual([...before, [k, address]])
  await settle()
}

// ───────── 照らし ─────────

const headings = () => [...document.querySelectorAll('h1')].map((h) => h.textContent ?? '')
/** 基本情報の画面に k が出ている（見出しの患者IDで見分ける。花子の3人は読みと生年月日が同じ）。 */
const shown = (k: Key) => headings().some((h) => h.startsWith('基本情報：') && h.includes(num7(k)))
const inBanner = () => keys.filter((k) => banner().textContent.includes(num7(k)))
async function expectOpen(k: Key, where: string): Promise<void> {
  await waitFor(() => expect(shown(k), `${where}：${k} が開いていない`).toBe(true))
  await settle()
  expect(shown(k), where).toBe(true)
  expect(inBanner(), `${where}：帯2の患者`).toEqual([k])
}
/** いま出ている画面：左の列の今の場所、見出し、帯2の患者、欄の中身と押せるか、フォーカス、窓。 */
const screenNow = () => ({
  place: [...document.querySelectorAll('nav [aria-current="page"]')].map((e) => e.textContent),
  headings: headings(),
  patient: inBanner(),
  fields: [...main().querySelectorAll<HTMLInputElement>('input, textarea, select')].map((f) => [f.type === 'radio' ? f.checked : f.value, f.disabled || f.closest('fieldset')?.disabled === true]),
  focus: document.activeElement === document.body ? null : document.activeElement,
  dialogs: screen.queryAllByRole('dialog').map((d) => d.textContent),
})
const LOADING = '患者の基本情報を読み込んでいます'
/** 応答を届けても、出ている画面が（途中の一瞬も）k の画面に替わらず、ほかの何も変わらない。 */
async function expectUntouched(k: Key, where: string, deliver: () => Promise<void>): Promise<void> {
  const before = screenNow()
  let flashed = false
  // k が「同一人物の疑い」の相手なら、帯2には初めから k の患者IDが出ている
  const observer = new MutationObserver(() => void (flashed ||= shown(k) || (inBanner().includes(k) && !before.patient.includes(k))))
  observer.observe(document.body, { childList: true, subtree: true, characterData: true })
  await deliver()
  await settle()
  observer.disconnect()
  expect({ ...screenNow(), focus: null }, `${where}：移った先の画面が変わった`).toEqual({ ...before, focus: null })
  expect(document.activeElement === before.focus || before.focus === null, `${where}：書いている欄からフォーカスが外れた`).toBe(true)
  expect(flashed, `${where}：一瞬、${k} の画面になった`).toBe(false)
  expect(main().textContent, `${where}：読み込み中の表示が残った`).not.toContain(LOADING)
  // やめた読み込みの失敗の文も出さない（画面の設計 (5)。患者の画面に出ると、いま開いている患者を読めなかったと読める。UI-6-12）
  expect(notices().filter((t) => /患者の基本情報を読み込めませんでした|この患者を開けませんでした/.test(t)), `${where}：やめた読み込みの失敗の文が出た`).toEqual([])
}
const notices = () => [...screen.queryAllByRole('status'), ...screen.queryAllByRole('alert')].map((n) => n.textContent)
const ABOUT_HANAKO = /試験|花子|シケン|ハナコ|1990/
/** 花子の登録ができたことが、移った先で分かる（患者IDで、後から探せる）。times は、職員が花子の登録を始めた回数。 */
const expectRegistrationKnown = (server: Server, where: string, times = 1) => {
  const known = notices().filter((t) => t.includes('登録') && t.includes(num7('hanakoNew')) && !/登録(されて|できて)いません|登録できません/.test(t))
  expect(known, `${where}：花子を登録できたこと（患者ID ${num7('hanakoNew')}）が分からない`).not.toEqual([])
  // 前の人の氏名・カナ・生年月日は、どの画面でも出さない（UI-6-12、画面の設計 (3)）
  expect(known.join(), `${where}：知らせに前の人の氏名・カナ・生年月日がある`).not.toMatch(ABOUT_HANAKO)
  expect(new Set(server.registrations('hanako').map((c) => c.body.requestId)).size, `${where}：花子を別の識別子で送り直した`).toBe(times)
}
/**
 * 花子を登録できたかどうか分かっていないことの知らせが、1件だけ出ている（文は、画面の設計 (3) の「分からない」と (4)）。
 * 探す手がかり（カナと生年月日）は［患者を探す］の画面でだけ出し、氏名はどの画面でも出さない。sentAt は、最後に送った時刻。
 */
async function expectUnclear(where: string, sentAt = '\\d{2}:\\d{2}'): Promise<void> {
  const text = new RegExp(`${sentAt} に送った前の登録は、できたかどうか分かっていません。入れ直す前に、［患者を探す］で、登録されているかを確かめてください。`)
  await waitFor(() => expect(notices().join('\n'), `${where}：前の登録ができたか分かっていないことが、分からない`).toMatch(text))
  expect(main().textContent.split('できたかどうか分かっていません'), `${where}：知らせが1件でない`).toHaveLength(2)
  const unclear = notices().filter((t) => text.test(t)).join('\n')
  if (headings().includes('患者を探す')) {
    expect(unclear, `${where}：探す手がかりがない`).toMatch(/（カナ「シケン\s?ハナコ」、生年月日 1990\/02\/02）/)
    expect(unclear, `${where}：知らせに前の人の氏名がある`).not.toMatch(/試験|花子/)
  } else {
    expect(unclear, where).toContain('カナと生年月日は、［患者を探す］の画面に出ます。')
    expect(unclear, `${where}：知らせに前の人の氏名・カナ・生年月日がある`).not.toMatch(ABOUT_HANAKO)
  }
}
const expectNoFalseRegistration = (where: string) => expect(notices().filter((t) => /登録しました/.test(t)), `${where}：登録できていないのに「登録しました」と出た`).toEqual([])

/** 直美の登録が、直美の内容と、花子とは別の識別子で送られ、直美が開く。 */
async function expectNaomiRegistered(server: Server, where: string): Promise<void> {
  await expectOpen('naomiNew', where)
  expect(main().textContent, where).toMatch(new RegExp(`登録しました.*${num7('naomiNew')}`))
  const sent = server.registrations('naomi')
  for (const { body } of sent) expect([body.name, body.birthDate, body.address], where).toEqual([people.naomi.name, '1966-06-06', people.naomi.address])
  const ids = new Set(sent.map((c) => c.body.requestId))
  expect(ids.size, where).toBe(1)
  expect(ids.has(server.registrations('hanako')[0]!.body.requestId), `${where}：花子と同じ識別子で送った`).toBe(false)
}

afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

// ───────── 移った先 ─────────

/** go：移って、作業を始める。carryOn：応答が届いた後も、その作業を続けられる。 */
type Place = { go: (server: Server) => Promise<void>; carryOn?: (server: Server) => Promise<void> }
const naomiCandidates = async (server: Server) => {
  server.duplicates.add('naomi')
  await fill('naomi')
  press(button('登録する'))
  await screen.findByRole('button', { name: DISTINCT })
}
const places: Record<string, Place> = {
  '患者を探す画面': { go: () => go(/患者を探す/), carryOn: () => open('taro') },
  '患者を探す画面（F2）': {
    go: async () => {
      fireEvent.keyDown(window, { key: 'F2' })
      await discardIfAsked()
    },
  },
  '予約一覧': { go: () => go('予約一覧') },
  'システムの状態': {
    go: async () => {
      press(button('システムの状態'))
      await discardIfAsked()
    },
  },
  '別の患者を開いて住所を書いている': {
    go: async () => {
      await open('hanakoAlike')
      await startWriting()
    },
    carryOn: (server) => saveWriting(server, 'hanakoAlike'),
  },
  '別の患者の過去の記録': {
    go: async () => {
      await open('hanakoAlike')
      await go('過去の記録')
    },
    carryOn: async () => {
      await go('基本情報')
      await expectOpen('hanakoAlike', '［基本情報］に戻った')
    },
  },
  '次の人の登録を入れている（E1 の1つ目の形）': {
    go: () => fill('naomi'),
    carryOn: async (server) => {
      press(button('登録する'))
      await expectNaomiRegistered(server, '次の人を登録した')
    },
  },
  '次の人の、重複の候補を見ている': {
    go: naomiCandidates,
    carryOn: async (server) => {
      press(button(DISTINCT), 0)
      await expectNaomiRegistered(server, '次の人を別人として登録した')
    },
  },
  '次の人を候補と照らし合わせている段（E1 の2つ目の形）': {
    go: async (server) => {
      await naomiCandidates(server)
      press(button(`患者ID ${num7('naomiKnown')} を開いて確かめる（まだ登録しません）`))
      await waitFor(() => expect(comparing()?.textContent).toContain(people.naomi.address))
      await settle()
    },
    carryOn: async (server) => {
      expect(comparing()?.textContent, '段に、次の人の入力が並んでいる').toContain(people.naomi.address)
      expect((button('住所・電話番号を変更する') as HTMLButtonElement).disabled, '段の間は書けない').toBe(true)
      press(button('別の人だった：登録に戻る'))
      press(await screen.findByRole('button', { name: DISTINCT }))
      await expectNaomiRegistered(server, '段から戻って登録した')
    },
  },
}

// ───────── 受入条件1(a)・2：登録の送信中 ─────────

describe('#1539 受入条件1(a)・2（HZ-007・患者の識別）：登録の送信中に画面を移り、後から登録できた応答が届いても、移った先は患者の画面に替わらず、登録できたことが分かる', () => {
  it.each(Object.keys(places))('移った先：%s', async (name) => {
    const place = places[name]!
    const server = await start()
    const held = await sendHanako(server)
    await place.go(server)
    await expectUntouched('hanakoNew', name, () => held.deliver())
    expectRegistrationKnown(server, name)
    expect(server.writes).toEqual([])
    await place.carryOn?.(server)
  })

  it('候補を見て［別人として登録する］で送った場合も、同じ（移った先：別の患者を開いて住所を書いている）', async () => {
    const server = await start()
    const held = await sendHanako(server, true)
    await open('hanakoAlike')
    await startWriting()
    await expectUntouched('hanakoNew', '別人として登録', () => held.deliver())
    expectRegistrationKnown(server, '別人として登録')
    await saveWriting(server, 'hanakoAlike')
  })

  it('二重に送った：［登録されたか確かめる］の送り直しの途中で移り、「既に登録されていた」（200）が届いた場合も、同じ（移った先：次の人の登録を入れている）', async () => {
    const server = await start()
    const first = await sendHanako(server)
    await first.deliver(() => problem(503, 'commit-outcome-unknown'))
    const again = server.holdRegistration()
    press(button('登録されたか確かめる'))
    await again.asked()
    await fill('naomi')
    await expectUntouched('hanakoNew', '送り直しの 200', () => again.deliver((c) => json(alreadyRegistered(server, c), 200)))
    expectRegistrationKnown(server, '送り直しの 200')
    press(button('登録する'))
    await expectNaomiRegistered(server, '次の人を登録した')
  })

  it('別の患者を読み込んでいる間に届いても、後から頼んだ患者が開く', async () => {
    const server = await start()
    const held = await sendHanako(server)
    const reading = server.holdRead('hanakoAlike')
    await pressRow('hanakoAlike')
    await reading.asked()
    await held.deliver()
    expect(shown('hanakoNew'), '登録した患者が開いた').toBe(false)
    await reading.deliver()
    await expectOpen('hanakoAlike', '後から頼んだ患者')
    expectRegistrationKnown(server, '別の患者を読み込んでいる間')
  })

  it.each(['先に送った人の応答が後', '先に送った人の応答が先'] as const)('次の人の登録も送っている（%s）：次の人だけが開き、2人とも登録できたことが分かる', async (order) => {
    const server = await start()
    const hanako = await sendHanako(server)
    await fill('naomi')
    const naomi = server.holdRegistration()
    press(button('登録する'))
    await naomi.asked()
    if (order === '先に送った人の応答が先') {
      await expectUntouched('hanakoNew', order, () => hanako.deliver())
      expect(main().textContent, '次の人は、まだ送っている').toContain('登録しています')
      await naomi.deliver()
    } else {
      await naomi.deliver()
      await expectOpen('naomiNew', order)
      await expectUntouched('hanakoNew', order, () => hanako.deliver())
    }
    await expectNaomiRegistered(server, order)
    expectRegistrationKnown(server, order)
  })

  it.each(['ロックの間', '解除の後'] as const)('送信中に画面をロックし、%sに届く：患者は開かず、消えた画面の続きで患者を読む要求も送らない（UI-6-12）。登録されていることがあると分かる', async (when) => {
    const server = await start()
    const held = await sendHanako(server)
    press(button('ロック', screen.getByRole('banner')))
    const dialog = await screen.findByRole('dialog', { name: '画面ロック' })
    await settle()
    // サーバーは、ロックの前に受け付けて登録している
    const done = () => held.deliver((c) => server.register(c))
    if (when === 'ロックの間') await done()
    fireEvent.change(within(dialog).getByLabelText('パスワード'), { target: { value: 'dummy-password-for-test' } })
    fireEvent.change(within(dialog).getByLabelText('ワンタイムコード'), { target: { value: '000000' } })
    press(button('再認証', dialog))
    await nav()
    await settle()
    if (when === '解除の後') await expectUntouched('hanakoNew', when, done)
    expect(shown('hanakoNew')).toBe(false)
    expect(inBanner()).toEqual([])
    expect(server.calls.filter((c) => byUrl(c.url) === 'hanakoNew'), `${when}：消えた画面の続きで、患者を読んだ`).toEqual([])
    expect(notices().filter((t) => /登録(されていることがある|しました|できています)/.test(t)), when).not.toEqual([])
  })

  it('対照（止めすぎない）：移らずに待てば、登録した患者が開く。確かめの窓で［この画面に残る］を選んだ後でも、開く', async () => {
    for (const stay of [false, true]) {
      const server = await start()
      const held = await sendHanako(server)
      if (stay) {
        press(within(await nav()).getByRole('button', { name: /患者を探す/ }))
        press(button('この画面に残る', leaveDialog()!))
      }
      await held.deliver()
      await expectOpen('hanakoNew', stay ? '残った' : '待った')
      expect(main().textContent).toMatch(new RegExp(`登録しました.*${num7('hanakoNew')}`))
      await startWriting()
      await saveWriting(server, 'hanakoNew')
      cleanup()
    }
  })
})
/** 200 の本文。同じ識別子の送り直しであることも照らす。 */
const alreadyRegistered = (server: Server, call: Call) => {
  const { requestId } = call.body
  expect(server.registrations('hanako').map((c) => c.body.requestId), '同じ識別子で送り直している').toEqual([requestId, requestId])
  return { patientId: patients.hanakoNew.patientId, patientNumber: patients.hanakoNew.patientNumber, demographicsVersionId: 'v-p-9-1', version: 1 }
}

describe('#1539 受入条件1(a)の3つ目の形（HZ-007・患者の識別）：前の人の登録の、登録できなかった・分からない応答が、次の人の登録に当たらない', () => {
  const answers: Record<string, () => Answer> = {
    '重複の候補（409）': () => duplicate('hanako'),
    '識別子の再使用（409）': () => problem(409, 'request-id-reused', { registeredPatient: { patientId: 'p-9', patientNumber: '12407' } }),
    '入力が不正（400）': () => problem(400, 'validation', { errors: { nameKana: ['カナの形が正しくありません'], address: ['住所が長すぎます'] } }),
    '権限がない（403）': () => problem(403, 'forbidden'),
    '結果が分からない（503）': () => problem(503, 'commit-outcome-unknown'),
    'サーバーの誤り（500）': () => problem(500, 'internal-error'),
    '通信が切れた': offline,
  }
  /** 登録できたかどうか分からない応答。 */
  const unclear = ['結果が分からない（503）', 'サーバーの誤り（500）', '通信が切れた']
  it.each(Object.keys(answers))('次の人の登録を入れている間に、前の人の%s が届く：候補も誤りも出ず、欄はそのまま書け、次の人を登録できる（503・500・切断では、前の登録ができたか分かっていないことも、氏名・カナ・生年月日なしで分かる。HZ-003）', async (name) => {
    const server = await start()
    const held = await sendHanako(server)
    await fill('naomi')
    await expectUntouched('hanakoNew', name, () => held.deliver(answers[name]))
    for (const text of ['登録の前に確かめてください', num7('hanakoKnown'), 'カナの形が正しくありません', '住所が長すぎます', '入力した内容とは違う内容で登録されています']) expect(main().textContent, name).not.toContain(text)
    expect(screen.queryByRole('button', { name: '登録されたか確かめる' }), name).toBeNull()
    expectNoFalseRegistration(name)
    // 捨てた書き込みを、黙って消さない（UI-6-12）
    if (unclear.includes(name)) await expectUnclear(name)
    press(button('登録する'))
    await expectNaomiRegistered(server, name)
  })

  it.each(['重複の候補（409）', '入力が不正（400）', '結果が分からない（503）'])('次の人の登録を送っている間に、前の人の%s が届く：次の人は送っている途中のままで、二重に送れない', async (name) => {
    const server = await start()
    const hanako = await sendHanako(server)
    await fill('naomi')
    const naomi = server.holdRegistration()
    press(button('登録する'))
    await naomi.asked()
    await expectUntouched('hanakoNew', name, () => hanako.deliver(answers[name]))
    expect(main().textContent, name).toContain('登録しています')
    for (const again of ['登録する', DISTINCT, '登録されたか確かめる']) expect(screen.queryByRole('button', { name: again }), `${name}：もう一度送れる`).toBeNull()
    await naomi.deliver()
    await expectNaomiRegistered(server, name)
    expect(server.registrations('naomi')).toHaveLength(1)
  })

  it.each(unclear)('途中で止まった（患者を探す画面へ移った後に、%s）：できたかどうか分かっていないことと、探す手がかり（カナと生年月日）が残る（patients-ui.md 4.4節の3。HZ-003）', async (name) => {
    const server = await start()
    const held = await sendHanako(server)
    await go(/患者を探す/)
    await expectUntouched('hanakoNew', name, () => held.deliver(answers[name]))
    expectNoFalseRegistration(name)
    await expectUnclear(name)
    expect(server.registrations('hanako')).toHaveLength(1)
  })

  it.each(['予約一覧', '別の患者を開いて住所を書いている', '別の患者の過去の記録'])('途中で止まった（%s へ移った後に、503）：どの画面でも、できたかどうか分かっていないことが、氏名・カナ・生年月日なしで分かる。その後［患者を探す］へ移ると、カナと生年月日が出る（画面の設計 (4)。HZ-003）', async (name) => {
    const place = places[name]!
    const server = await start()
    const held = await sendHanako(server)
    await place.go(server)
    await expectUntouched('hanakoNew', name, () => held.deliver(answers['結果が分からない（503）']))
    expectNoFalseRegistration(name)
    await expectUnclear(name)
    await place.carryOn?.(server)
    await go(/患者を探す/)
    await expectUnclear(`${name} から患者を探すへ`)
  })

  it.each(['予約一覧', '次の人の登録を入れている（E1 の1つ目の形）'])('途中で止まった（登録の画面で「確かめられませんでした」と出てから、%s へ移る）：できたかどうか分かっていないことが、移った先でも分かる（画面の設計 (4)。HZ-003）', async (name) => {
    const place = places[name]!
    const server = await start()
    const held = await sendHanako(server)
    await held.deliver(answers['結果が分からない（503）'])
    expect(button('登録されたか確かめる')).toBeDefined()
    await place.go(server)
    await expectUnclear(name)
    await place.carryOn?.(server)
  })

  it.each(['入力が不正（400）', '権限がない（403）'])('［登録されたか確かめる］の送り直しの途中で移り、%s が届く：最初の送信が通っていないとは言えないので、「できませんでした」でなく「分かっていません」と出る。時刻は、最後に送った時刻（画面の設計 (2)・(3)。HZ-003）', async (name) => {
    vi.useFakeTimers({ toFake: ['Date'], now: new Date('2026-12-12T01:12:00Z') })
    const server = await start()
    const first = await sendHanako(server)
    await first.deliver(answers['結果が分からない（503）'])
    vi.setSystemTime(new Date('2026-12-12T01:15:00Z'))
    const again = server.holdRegistration()
    press(button('登録されたか確かめる'))
    await again.asked()
    vi.setSystemTime(new Date('2026-12-12T01:18:00Z'))
    await go('予約一覧')
    await expectUntouched('hanakoNew', name, () => again.deliver(answers[name]))
    await expectUnclear(name, '10:15')
    expect(notices().filter((t) => /登録.*できませんでした|まだ登録していません/.test(t)), `${name}：登録されていないと言い切った`).toEqual([])
  })
})

// ───────── 登録できた後の、患者の読み込み中 ─────────

/** 患者の詳細の読みの、後から届く応答。 */
const readAnswers: Record<string, (() => Answer) | undefined> = {
  '読めた（200）': undefined,
  '開く理由が要る（403）': () => problem(403, 'access-reason-required'),
  '読めない（500）': () => problem(500, 'internal-error'),
  '開けない（404）': () => problem(404, 'not-found'),
}

describe('#1539 受入条件1(a)・(b)・2（HZ-007・HZ-003）：登録はできて、その患者を読み込んでいる間に画面を移り、後から読みの応答が届いても、移った先は替わらず、登録できたことが分かる', () => {
  const moves = ['予約一覧', '別の患者を開いて住所を書いている', '次の人の登録を入れている（E1 の1つ目の形）']
  it.each(moves.flatMap((m) => Object.keys(readAnswers).map((a) => [m, a] as const)))('移った先：%s、応答：%s', async (move, answer) => {
    const where = `${move}・${answer}`
    const place = places[move]!
    const server = await start()
    const held = await sendHanako(server)
    const reading = server.holdRead('hanakoNew')
    await held.deliver()
    await reading.asked()
    await place.go(server)
    await expectUntouched('hanakoNew', where, () => reading.deliver(readAnswers[answer]))
    expectRegistrationKnown(server, where)
    await place.carryOn?.(server)
  })
})

// ───────── 受入条件1(b)・2：患者の読み込み中 ─────────

describe('#1539 受入条件1(b)・2（HZ-007・患者の識別）：患者の読み込み中に画面を移り、後から応答が届いても、移った先は替わらない', () => {
  /** 太郎を開いた後、太朗（同じ読み）を読み込んでいる間に移る。 */
  const moves: Record<string, Place> = {
    '左の列の［基本情報］で前の患者に戻り、住所を書いている': {
      go: async () => {
        await go('基本情報')
        await expectOpen('taro', '前の患者に戻った')
        await startWriting()
      },
      carryOn: (server) => saveWriting(server, 'taro'),
    },
    '前の患者の過去の記録': {
      go: () => go('過去の記録'),
      carryOn: async () => {
        await go('基本情報')
        await expectOpen('taro', '前の患者のまま')
      },
    },
    // 次の2つは、左の列の共通の口（Workspace の go）を通らない移り先
    '前の患者の［検査結果］': {
      go: async () => {
        await go('検査結果')
        await expectLabResults('検査結果へ移った')
      },
      carryOn: async (server) => {
        await expectLabResults('届いた後')
        expect(new Set(server.calls.filter((c) => c.url.includes('/lab-results')).map((c) => byId(c.url.split('/')[3]!))), '検査結果を読んだ患者').toEqual(new Set(['taro']))
        await go('基本情報')
        await expectOpen('taro', '前の患者のまま')
        await startWriting()
        await saveWriting(server, 'taro')
      },
    },
    '業務の一覧の［未確認の結果］': {
      go: async () => {
        await go(/^未確認の結果/)
        await screen.findByRole('heading', { level: 1, name: '未確認の結果' })
        await screen.findByText('自分が確認する未確認の結果はありません。')
      },
      carryOn: async (server) => {
        await go('基本情報')
        await expectOpen('taro', '前の患者のまま')
        await startWriting()
        await saveWriting(server, 'taro')
      },
    },
    '予約一覧': places['予約一覧']!,
    'システムの状態': places['システムの状態']!,
    '次の人の登録を入れている': places['次の人の登録を入れている（E1 の1つ目の形）']!,
  }
  /** 太郎の検査結果の画面が出ている。 */
  const expectLabResults = async (where: string) => {
    await waitFor(() => expect(main().textContent, where).toContain('この患者の検査結果はありません。'))
    expect(within(main()).getByRole('heading', { name: /^検査結果/ }).textContent, where).toContain(num7('taro'))
    expect(inBanner(), `${where}：帯2の患者`).toEqual(['taro'])
  }
  const loading = async (server: Server) => {
    const held = server.holdRead('taroAlike')
    await pressRow('taroAlike')
    await held.asked()
    return held
  }
  const naomiAlone = async () => {
    press(button('登録する'))
    await expectOpen('naomiNew', '次の人を登録した')
  }

  it.each(Object.keys(moves).flatMap((m) => Object.keys(readAnswers).map((a) => [m, a] as const)))('移った先：%s、応答：%s', async (move, answer) => {
    const where = `${move}・${answer}`
    const server = await start()
    await open('taro')
    const held = await loading(server)
    await moves[move]!.go(server)
    await expectUntouched('taroAlike', where, () => held.deliver(readAnswers[answer]))
    expect(server.writes).toEqual([])
    await (move === '次の人の登録を入れている' ? naomiAlone() : moves[move]!.carryOn?.(server))
  })

  it('開く理由を選んだ後の読み込みの間に、［基本情報］で前の患者に戻っても、同じ', async () => {
    const server = await start()
    await open('taro')
    const held = await loading(server)
    await held.deliver(readAnswers['開く理由が要る（403）'], 'まだ止める')
    const dialog = await screen.findByRole('dialog', { name: /この患者を開く理由を選んでください/ })
    fireEvent.click(within(dialog).getByRole('radio', { name: '来院の準備' }))
    press(button('開く', dialog))
    await held.asked()
    await moves['左の列の［基本情報］で前の患者に戻り、住所を書いている']!.go(server)
    await expectUntouched('taroAlike', '理由を選んだ後', () => held.deliver())
    await saveWriting(server, 'taro')
  })

  it('開いている患者がいないとき：予約一覧へ移った後に届いても、患者は開かない', async () => {
    const server = await start()
    const held = await loading(server)
    await go('予約一覧')
    await expectUntouched('taroAlike', '開いている患者がいない', () => held.deliver())
    expect(within(await nav()).queryByRole('button', { name: '基本情報' })).toBeNull()
  })

  it('対照（止めすぎない）：移らずに待てば開く。移って捨てた後も、もう一度押せば開いて書ける', async () => {
    const server = await start()
    await open('taro')
    const first = await loading(server)
    await first.deliver()
    await expectOpen('taroAlike', '待った')
    await open('taro')
    const second = await loading(server)
    await go('予約一覧')
    await second.deliver()
    await open('taroAlike')
    await startWriting()
    await saveWriting(server, 'taroAlike')
  })
})

// ───────── 画面の設計 (5)：読み込み中に、いま出ている画面の行き先をもう一度押す ─────────

describe('#1539 受入条件1(b)・2、画面の設計 (5)（HZ-007・患者の識別）：患者の読み込み中に、いま出ているのと同じ画面をもう一度押す・探し直すと、押した時点で読み込みをやめ、後から応答が届いても替わらない', () => {
  const answerNames = Object.keys(readAnswers)
  /** 押した直後（次の応答を待たない）に、読み込みをやめている。 */
  const expectStopped = (where: string) => expect(main().textContent, `${where}：押した時点で、読み込みをやめていない`).not.toContain(LOADING)
  const searchForm = () => screen.getByRole('form', { name: '患者を探す条件' })
  const startTyping = () => type('患者ID', '123')
  const openByRow = async (k: Key) => {
    fireEvent.keyDown(screen.getByRole('row', { name: new RegExp(num7(k)) }), { key: 'Enter' })
    await expectOpen(k, '探し直した患者')
  }
  /** ［患者を探す］の画面のままの押し直し。press：押す。then：その後の作業を始める。carryOn：届いた後も続けられる。 */
  const again: Record<string, { press: () => void; then: () => Promise<void> | void; carryOn: () => Promise<void> }> = {
    'F2': { press: () => fireEvent.keyDown(window, { key: 'F2' }), then: startTyping, carryOn: () => open('hanakoKnown') },
    '左の列の［患者を探す］': { press: () => press(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: /患者を探す/ })), then: startTyping, carryOn: () => open('hanakoKnown') },
    '別の人を［探す］': {
      press: () => {
        type('患者ID', patients.hanakoKnown.patientNumber)
        press(button('探す'))
      },
      then: async () => void (await screen.findByRole('row', { name: new RegExp(num7('hanakoKnown')) })),
      carryOn: () => openByRow('hanakoKnown'),
    },
    '別の人を、欄の Enter で探す': {
      press: () => {
        type('患者ID', patients.hanakoKnown.patientNumber)
        // jsdom は、欄の Enter でフォームを送らない
        fireEvent.submit(searchForm())
      },
      then: async () => void (await screen.findByRole('row', { name: new RegExp(num7('hanakoKnown')) })),
      carryOn: () => openByRow('hanakoKnown'),
    },
  }
  it.each(Object.keys(again).flatMap((w) => answerNames.map((a) => [w, a] as const)))('［患者を探す］で行を開いた直後に、%s、応答：%s', async (way, answer) => {
    const where = `${way}・${answer}`
    const server = await start()
    await open('taro')
    const held = server.holdRead('taroAlike')
    await pressRow('taroAlike')
    await held.asked()
    expect(main().textContent, '読み込み中').toContain(LOADING)
    again[way]!.press()
    expectStopped(where)
    await again[way]!.then()
    await settle()
    await expectUntouched('taroAlike', where, () => held.deliver(readAnswers[answer]))
    await again[way]!.carryOn()
  })

  /** 太郎を開き、帯2の「同一人物の疑い」の相手（太朗）を読み込んでいる。基本情報は出たまま。 */
  const loadLinked = async (server: Server, writing: boolean) => {
    server.linked.set('taro', 'taroAlike')
    await pressRow('taro')
    await waitFor(() => expect(shown('taro')).toBe(true))
    await settle()
    if (writing) await startWriting()
    const held = server.holdRead('taroAlike')
    press(button(`患者ID ${num7('taroAlike')}`, banner()))
    await discardIfAsked()
    await held.asked()
    expect(main().textContent, '読み込み中').toContain(LOADING)
    expect(shown('taro'), '読み込みの間は、基本情報が出たまま').toBe(true)
    return held
  }
  it.each(answerNames)('基本情報を出したまま相手を読み込んでいる間に、左の列の［基本情報］を押す：画面も書きかけもそのままで、読み込みだけをやめる。応答：%s', async (answer) => {
    const server = await start()
    const held = await loadLinked(server, false)
    await startWriting()
    const before = screenNow()
    press(within(await nav()).getByRole('button', { name: '基本情報' }))
    expectStopped(answer)
    expect({ ...screenNow(), focus: null }, `${answer}：押し直しで、画面か書きかけが変わった`).toEqual({ ...before, focus: null })
    await expectUntouched('taroAlike', answer, () => held.deliver(readAnswers[answer]))
    await saveWriting(server, 'taro')
  })

  it.each(['窓が出ている間', '［この画面に残る］の後'] as const)('読み込み中に行き先を押し、離れる前の確かめで［この画面に残る］を選んでも、読み込みは戻らない（応答が届くのは%s）', async (when) => {
    const server = await start()
    const held = await loadLinked(server, true)
    press(within(await nav()).getByRole('button', { name: '予約一覧' }))
    const dialog = leaveDialog()
    expect(dialog, '書きかけがあるので、確かめが出る').not.toBeNull()
    expectStopped(when)
    const deliver = () => expectUntouched('taroAlike', when, () => held.deliver())
    if (when === '窓が出ている間') await deliver()
    press(button('この画面に残る', dialog!))
    await settle()
    if (when === '［この画面に残る］の後') await deliver()
    expect(leaveDialog()).toBeNull()
    expect(shown('taro'), when).toBe(true)
    await saveWriting(server, 'taro')
  })

  it('対照（止めすぎない）：欄に打つだけでは、読み込みをやめない（待てば開く）', async () => {
    const server = await start()
    await open('taro')
    const held = server.holdRead('taroAlike')
    await pressRow('taroAlike')
    await held.asked()
    type('患者ID', '999')
    type('カナ（先頭から）', 'カク')
    await settle()
    expect(main().textContent, '読み込みが続いている').toContain(LOADING)
    await held.deliver()
    await expectOpen('taroAlike', '欄に打っただけ')
  })
})

// ───────── 画面の設計 (1)：離れる前の確かめの窓が出ている間に、登録の応答が届く ─────────

describe('#1539 受入条件1(a)・2、画面の設計 (1)（HZ-007・HZ-003）：送信中に離れる前の確かめの窓が出ている間に届いた登録の応答は、答えるまで当てない', () => {
  /** answer：届く応答。stayed：残ったら、ふつうの登録と同じに当たる。left：移ったら、前の登録の結果として知らせる。 */
  const lates: Record<string, { answer?: () => Answer; stayed: (server: Server) => Promise<void>; left: (server: Server) => Promise<void> | void }> = {
    '登録できた（201）': {
      stayed: async (server) => {
        await expectOpen('hanakoNew', '残った')
        expect(main().textContent).toMatch(new RegExp(`登録しました.*${num7('hanakoNew')}`))
        await startWriting()
        await saveWriting(server, 'hanakoNew')
      },
      left: (server) => expectRegistrationKnown(server, '移った'),
    },
    '重複の候補（409）': {
      answer: () => duplicate('hanako'),
      stayed: async (server) => {
        press(await screen.findByRole('button', { name: DISTINCT }), 0)
        await expectOpen('hanakoNew', '残って、別人として登録した')
        expect(new Set(server.registrations('hanako').map((c) => c.body.requestId)).size).toBe(1)
      },
      left: () => expect(notices().join('\n')).toMatch(/\d{2}:\d{2} に送った前の登録は、まだ登録していません。/),
    },
    '入力が不正（400）': {
      answer: () => problem(400, 'validation', { errors: { address: ['住所が長すぎます'] } }),
      stayed: async () => {
        expect(main().textContent).toContain('住所が長すぎます')
        type('住所', '架空県架空市花見台9')
        press(button('登録する'))
        await expectOpen('hanakoNew', '残って、直して登録した')
      },
      left: () => expect(notices().join('\n')).toMatch(/\d{2}:\d{2} に送った前の登録は、できませんでした。/),
    },
    '結果が分からない（503）': {
      answer: () => problem(503, 'commit-outcome-unknown'),
      stayed: async (server) => {
        press(await screen.findByRole('button', { name: '登録されたか確かめる' }))
        await expectOpen('hanakoNew', '残って、登録されたか確かめた')
        expect(new Set(server.registrations('hanako').map((c) => c.body.requestId)).size).toBe(1)
      },
      left: () => expectUnclear('移った'),
    },
  }
  const readsOfHanako = (server: Server) => server.calls.filter((c) => byUrl(c.url) === 'hanakoNew')
  /** 窓の後ろで応答が届いても、画面も窓も知らせも変わらず、登録した患者を読みにも行かない。 */
  const expectHeldBack = async (server: Server, held: Held, name: string) => {
    const before = notices()
    await expectUntouched('hanakoNew', `${name}：窓が出ている間`, () => held.deliver(lates[name]!.answer))
    expect(notices(), `${name}：窓が出ている間に、知らせが変わった`).toEqual(before)
    expect(main().textContent, `${name}：窓の後ろは、送っている途中のまま`).toContain('登録しています')
    expect(readsOfHanako(server), `${name}：答える前に、登録した患者を読んだ`).toEqual([])
  }
  const askToLeave = async () => {
    press(within(await nav()).getByRole('button', { name: '予約一覧' }))
    const dialog = leaveDialog()
    expect(dialog, '送っている間に移ろうとしたら、確かめが出る').not.toBeNull()
    return dialog!
  }
  /** 登録は取り消されないので、「登録されていません」と言い切らない（HZ-003）。 */
  const expectSentText = (dialog: HTMLElement) => {
    expect(dialog.textContent).toContain('登録を送りました。できたかどうかは、まだこの画面に出ていません。移っても、登録は取り消されません。結果は、移った先の画面の上に出します。')
    expect(dialog.textContent).not.toContain('登録されていません')
  }

  it.each(Object.keys(lates))('%s が届いた後に［この画面に残る］：ふつうの登録と同じに当たり、続けられる', async (name) => {
    const server = await start()
    const held = await sendHanako(server)
    const dialog = await askToLeave()
    await expectHeldBack(server, held, name)
    expectSentText(dialog)
    press(button('この画面に残る', dialog))
    await settle()
    expect(leaveDialog()).toBeNull()
    await lates[name]!.stayed(server)
  })

  it.each(Object.keys(lates))('%s が届いた後に［入力を捨てて移る］：移った先は替わらず、前の登録の結果が1件だけ知らされる', async (name) => {
    const server = await start()
    const held = await sendHanako(server)
    const dialog = await askToLeave()
    await expectHeldBack(server, held, name)
    expectSentText(dialog)
    press(button('入力を捨てて移る', dialog))
    await screen.findByRole('heading', { level: 1, name: '予約一覧' })
    await settle()
    expect(shown('hanakoNew'), name).toBe(false)
    expect(inBanner(), name).toEqual([])
    expect(screen.queryAllByRole('dialog'), name).toEqual([])
    for (const text of [num7('hanakoKnown'), '住所が長すぎます']) expect(main().textContent, name).not.toContain(text)
    expect(readsOfHanako(server), `${name}：移った後に、登録した患者を読んだ`).toEqual([])
    await lates[name]!.left(server)
    expect(main().textContent.split('に送った前の登録'), `${name}：知らせが1件でない`).toHaveLength(2)
    expect(notices().join('\n'), `${name}：知らせに前の人の氏名・カナ・生年月日がある`).not.toMatch(ABOUT_HANAKO)
    expect(server.registrations('hanako')).toHaveLength(1)
  })

  it.each(['この画面に残る', '入力を捨ててログアウトする'])('ログアウトの前の確かめの窓が出ている間に 201 が届き、［%s］：答えるまで当てない', async (choice) => {
    const server = await start()
    const held = await sendHanako(server)
    press(button('ログアウト', screen.getByRole('banner')))
    const dialog = await screen.findByRole('dialog', { name: 'ログアウトする前に確かめてください' })
    await expectHeldBack(server, held, '登録できた（201）')
    expect(dialog.textContent).toContain('登録を送りました。できたかどうかは、まだこの画面に出ていません。ログアウトしても登録は取り消されませんが、結果の知らせは出ません。この画面に残って、結果を待ってください。')
    press(button(choice, dialog))
    if (choice === 'この画面に残る') return lates['登録できた（201）']!.stayed(server)
    await waitFor(() => expect(screen.queryByRole('navigation', { name: '業務の行き先' })).toBeNull())
    await settle()
    expect(readsOfHanako(server), 'ログアウトした後に、登録した患者を読んだ').toEqual([])
    expect(document.body.textContent).not.toContain(num7('hanakoNew'))
  })
})

// ───────── 主な防御を、順番を変えても成り立つかで確かめる（design-and-verification.md 3.5） ─────────

function mulberry32(seed: number): () => number {
  let a = seed >>> 0
  return () => {
    a = (a + 0x6d2b79f5) >>> 0
    let t = a
    t = Math.imul(t ^ (t >>> 15), t | 1)
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61)
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296
  }
}
const opNames = ['登録を送って移る', '読み込み中に移る', '前の患者に戻って書く', '遅れて届く', '探して開く', '書いて保存する', '次の人を登録する'] as const

describe('#1539 受入条件2（HZ-007・患者の識別。順番を変えても成り立つ）', () => {
  // どの操作も1回以上通るよう、初めの1巡は順だけを乱数で決め、残りを乱数で選ぶ。遅れている応答は、何件でも溜め、届く順も乱数で決める
  it.each([1539, 7, 20261231])('種 %i：登録の送信・患者の読み込み・移動・記録と、遅れた応答の到着をどの順でしても、出ている患者は職員が最後に開いた患者で、記録もその患者にだけ入る', async (seed) => {
    const rand = mulberry32(seed)
    const pick = <T,>(xs: readonly T[]): T => xs[Math.floor(rand() * xs.length)]!
    const first = [...opNames].map((op) => [rand(), op] as const).sort((a, b) => a[0] - b[0]).map(([, op]) => op)
    const known: readonly Key[] = ['taro', 'taroAlike', 'hanakoKnown', 'hanakoAlike']
    const server = await start()
    const ops: string[] = []
    const late: { of: Key; held: Held; registration: boolean }[] = []
    const written: [Key, string][] = []
    let delivered = 0
    let sent = 0
    /** 職員が最後に開いた患者（登録の画面へ移ると閉じる）。 */
    let current: Key | null = null
    const leave = () => go(pick(['予約一覧', /患者を探す/]))
    const arrive = async (where: string) => {
      const { of, held, registration } = late.splice(Math.floor(rand() * late.length), 1)[0]!
      const answer = registration ? pick([undefined, undefined, () => duplicate('hanako'), () => problem(503, 'commit-outcome-unknown')]) : readAnswers[pick(Object.keys(readAnswers))]
      await expectUntouched(of, where, () => held.deliver(answer))
      if (registration && answer === undefined) expectRegistrationKnown(server, where, sent)
      delivered++
    }
    const load = async () => {
      const k = pick(known.filter((x) => x !== current && late.every((l) => l.of !== x)))
      const held = server.holdRead(k)
      await pressRow(k)
      await held.asked()
      held.stop()
      late.push({ of: k, held, registration: false })
    }
    const openOne = async () => {
      const k = pick(known.filter((x) => x !== current))
      await open(k)
      current = k
    }
    for (let i = 0; i < 18; i++) {
      const op = i < first.length ? first[i]! : pick(opNames)
      ops.push(op)
      const where = `種${seed}：${ops.join('→')}`
      switch (op) {
        case '登録を送って移る': {
          const held = await sendHanako(server)
          sent++
          current = null
          late.push({ of: 'hanakoNew', held, registration: true })
          await leave()
          break
        }
        case '読み込み中に移る':
          if (late.length >= 3) await arrive(where)
          await load()
          await go('予約一覧')
          break
        case '前の患者に戻って書く': {
          if (current === null) await openOne()
          if (late.length >= 3) await arrive(where)
          await load()
          await go('基本情報')
          const address = `架空県架空市書きかけ${i}`
          await startWriting(address)
          await arrive(where)
          await saveWriting(server, current!, address)
          written.push([current!, address])
          break
        }
        case '遅れて届く':
          if (late.length === 0) {
            await load()
            await go('予約一覧')
          }
          await arrive(where)
          break
        case '探して開く':
          await openOne()
          break
        case '書いて保存する': {
          if (current === null) await openOne()
          else if (!shown(current)) await go('基本情報')
          await expectOpen(current!, where)
          const address = `架空県架空市保存${i}`
          await startWriting(address)
          await saveWriting(server, current!, address)
          written.push([current!, address])
          break
        }
        case '次の人を登録する':
          await fill('naomi')
          current = null
          if (late.length > 0) await arrive(where)
          press(button('登録する'))
          await expectOpen('naomiNew', where)
          current = 'naomiNew'
          break
      }
      expect(inBanner(), `${where}：帯2の患者`).toEqual(current === null ? [] : [current])
      for (const k of keys) if (k !== current) expect(shown(k), `${where}：${k} が開いている`).toBe(false)
      expect(server.writes, where).toEqual(written)
    }
    expect(new Set(ops)).toEqual(new Set(opNames))
    expect(delivered).toBeGreaterThanOrEqual(3)
    expect(written.length).toBeGreaterThanOrEqual(2)
  })
})
