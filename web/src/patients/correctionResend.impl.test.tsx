// #1391 の実装の試験（受入は correctionResend.acceptance.test.tsx）：訂正が断られた後・読み直しで版が替わった後の、
// 知らせの文・フォーカス・続けての押しと、「触った欄」の決め方（docs/specs/patients-ui.md 4.6節）。架空の患者・職員だけを使う。
import { act, cleanup, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'
import type { Demographics } from './api'
import { carryInput, inputOf, isTouched } from './correctionInput'

const me = { staffId: 's-me', displayName: '架空 事務' }
const colleague = { staffId: 's-other', displayName: '架空 看子' }
const taro = { name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male', postalCode: '1000001', address: '架空県架空市1-2-3', phone: '00000000000' }
type Demo = typeof taro
const keys = Object.keys(taro) as (keyof Demo)[]
const identity = ['name', 'nameKana', 'birthDate', 'sex']
type Staff = typeof me
type Ver = Demo & { versionId: string; version: number; recordedBy: Staff }

const reply = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string, extra: object = {}) => reply({ type: `urn:zero:problem:${type}`, title: 'x', status, ...extra }, status)

/** 太郎（12340）だけの、版を持つ偽のサーバー。断る条件と応答の形は受入テストの偽のサーバーと同じ。 */
function serve() {
  const versions: Ver[] = [{ ...taro, versionId: 'v-1', version: 1, recordedBy: me }]
  const now = () => versions[versions.length - 1] as Ver
  const s = {
    versions,
    now,
    sent: [] as Record<string, unknown>[],
    /** 訂正の応答を差し替える。'lost'：届かずに切れる。'dropped'：処理するが応答が届かない。 */
    answer: undefined as undefined | 'lost' | 'dropped' | (() => Response),
    holdRead: undefined as undefined | Promise<void>,
    /** 確かめの準備（訂正後のカナ・生年月日の検索）の応答。 */
    prepare: undefined as undefined | (() => Promise<Response>),
    add: (patch: Partial<Demo>, by: Staff = colleague) => void versions.push({ ...now(), ...patch, versionId: `v-${versions.length + 1}`, version: versions.length + 1, recordedBy: by }),
  }
  const meta = (v: Ver) => ({ versionId: v.versionId, version: v.version, changeKind: v.version === 1 ? 'registration' : 'contact_update', recordedAt: `2026-12-28T01:0${v.version}:00Z`, recordedBy: v.recordedBy })
  const row = () => ({ ...now(), patientId: 'p-1', patientNumber: '12340', age: 46, hasSameKana: false, hasActiveIdentityLink: false })
  const detail = () => ({
    ...row(),
    demographicsVersion: meta(now()),
    registeredAt: '2026-12-01T00:00:00Z',
    registeredBy: me,
    identityLinks: [],
    pendingCorrectionReview: false,
    visitInfoAvailable: false,
    lastVisitDate: null,
    versions: [...versions].reverse().map((v) => ({ ...v, ...meta(v), changedFields: [], reason: null })),
    identityLinkHistory: [],
  })
  const correct = (body: Record<string, unknown>) => {
    if (keys.every((k) => now()[k] === body[k])) return reply({ patientId: 'p-1', demographicsVersion: meta(now()), sameKanaAndBirthDatePatientCount: null })
    if (body.expectedVersionId !== now().versionId) return problem(409, 'version-conflict', meta(now()))
    s.add(Object.fromEntries(keys.map((k) => [k, body[k]])) as Demo, me)
    return reply({ patientId: 'p-1', demographicsVersion: meta(now()), sameKanaAndBirthDatePatientCount: 0 }, 201)
  }
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Record<string, unknown>) : {}
      if (url === '/api/patients/correction-reviews/count') return reply({ count: 0 })
      if (url === '/api/patients/search') {
        if (body.patientNumber !== undefined) return reply({ results: [Number(body.patientNumber) === 23457 ? { ...row(), patientId: 'p-2', patientNumber: '23457', name: '試験　花子' } : row()], truncated: false })
        return s.prepare === undefined ? reply({ results: [], truncated: false }) : s.prepare()
      }
      if (url.startsWith('/api/patients/p-1?')) {
        await s.holdRead
        return reply(detail())
      }
      if (url === '/api/patients/p-1/identity-links') return reply({}, 201)
      if (url === '/api/patients/p-1/demographics-versions') {
        s.sent.push(body)
        if (s.answer === 'lost') throw new TypeError('Failed to fetch')
        if (typeof s.answer === 'function') return s.answer()
        const answered = correct(body)
        if (s.answer === 'dropped') throw new TypeError('Failed to fetch')
        return answered
      }
      return new Response('', { status: 404 })
    }),
  )
  return s
}

const baseSession: Session = {
  userId: 'dev-clerk',
  displayName: '架空 事務',
  roles: ['clerk'],
  permissions: ['patient.basic.read', 'patient.register', 'patient.register.view', 'patient.duplicate_flag', 'patient.duplicate_flag.view'],
  idleTimeoutSeconds: 600, environment: null,
}
const clock = { now: 0 }
let server: ReturnType<typeof serve>
const onUnauthorized = vi.fn()
const onForbidden = vi.fn()
beforeEach(() => {
  clock.now = 10_000
  vi.spyOn(performance, 'now').mockImplementation(() => clock.now)
  onUnauthorized.mockClear()
  onForbidden.mockClear()
  server = serve()
})
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

const settle = () => act(async () => void (await new Promise((r) => setTimeout(r, 10))))
function deferred() {
  let resolve: () => void = () => undefined
  const promise = new Promise<void>((r) => (resolve = r))
  return { promise, resolve }
}
const click = (name: string | RegExp, scope?: HTMLElement) => fireEvent.click((scope === undefined ? screen : within(scope)).getByRole('button', { name }))
const form = () => screen.getByRole('form', { name: /の訂正$|の変更$/, hidden: true })
const field = (label: string) => within(form()).getByLabelText<HTMLInputElement>(label)
const put = (label: string, value: string) => fireEvent.change(field(label), { target: { value } })
const notice = (text: RegExp) => screen.findByText(text)

async function start(mode: 'identity' | 'contact', session: Session = baseSession) {
  render(<Workspace session={session} patient={null} onUnauthorized={onUnauthorized} onForbidden={onForbidden} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: /患者を探す/ }))
  fireEvent.change(screen.getByLabelText('患者ID'), { target: { value: '12340' } })
  click('探す')
  fireEvent.keyDown(await screen.findByRole('row', { name: /患者ID 0012340/ }), { key: 'Enter' })
  await screen.findByRole('heading', { name: /基本情報：架空　太郎/ })
  open(mode)
}
function open(mode: 'identity' | 'contact') {
  click(mode === 'identity' ? '氏名・生年月日・性別を訂正する' : '住所・電話番号を変更する')
  if (mode === 'identity') put('訂正の理由*', '試験：登録時の誤り')
}
/** 住所・電話番号の変更を、間を置いて1回送る。 */
async function save() {
  clock.now += 5_000
  click('保存する')
  await settle()
}
async function correct() {
  clock.now += 5_000
  click('訂正の内容を確かめる')
  click('訂正する', await screen.findByRole('dialog', { name: '訂正の内容を確かめてください' }))
  await settle()
}
/** 同一人物の疑いの印を付ける（終わると患者を読み直す）。 */
async function addLink() {
  click('同一人物の疑いの印を付ける')
  const dialog = await screen.findByRole('dialog', { name: '同一人物の疑いの印を付ける' })
  const id = within(dialog).getByLabelText('相手の患者ID')
  fireEvent.change(id, { target: { value: '23457' } })
  fireEvent.keyDown(id, { key: 'Enter' })
  await within(dialog).findByRole('table')
  fireEvent.change(within(dialog).getByLabelText('理由*'), { target: { value: '試験' } })
  click('印を付ける', dialog)
  await settle()
}

describe('REQ-208・UI-6-7（#1391）：「触った欄」は、サーバーの保存の形で比べて決める', () => {
  it.each([
    ['郵便番号', 'postalCode', '100-0001', '2000002'],
    ['郵便番号', 'postalCode', '１００－０００１', '2000002'],
    ['電話番号', 'phone', '(000) 0000-0000', '00099999999'],
    ['住所', 'address', '　架空県架空市1-2-3 ', '架空県架空市9-9'],
  ] as const)('%sを、書き方だけ変えて入れ直した（%s：%s）：触っていないのと同じ。別の職員の直しに替わり、送っても前の値に戻らない', async (label, key, same, theirs) => {
    await start('contact')
    put(label, same)
    const own = key === 'address' ? { label: '電話番号', patch: { phone: '00077777777' } } : { label: '住所', patch: { address: '架空県架空市7-7' } }
    put(own.label, Object.values(own.patch)[0] as string)
    server.add({ [key]: theirs })
    await save()
    expect(field(label).value).toBe(theirs)
    await save()
    expect(server.versions).toHaveLength(3)
    expect(server.now()).toMatchObject({ ...taro, [key]: theirs, ...own.patch, recordedBy: me })
  })

  it('読めない日付や空にした欄は触った欄。1900年より前の生年月日（欄では入れられない）も、触っていなければ最新の内容に替わる', () => {
    const before = { ...taro, birthDate: '1890-05-05' } as Demographics
    const after = { ...before, birthDate: '1891-06-06', phone: '00099999999' } as Demographics
    const untouched = inputOf(before)
    expect(isTouched(untouched, before, 'birthDate')).toBe(false)
    expect(carryInput(untouched, before, after)).toEqual(inputOf(after))
    const typed = { ...untouched, birthDate: '1981', phone: '' }
    expect(carryInput(typed, before, after)).toEqual({ ...inputOf(after), birthDate: '1981', phone: '' })
  })

  it('印を付けた後の読み直しを待つ間に打った入力も、読み直しで消えず、触っていない欄だけが替わる', async () => {
    await start('contact')
    const hold = deferred()
    server.holdRead = hold.promise
    server.add({ phone: '00099999999' })
    await addLink()
    put('住所', '架空県架空市7-7')
    expect(field('電話番号').value).toBe('00000000000')
    hold.resolve()
    await settle()
    expect([field('住所').value, field('電話番号').value]).toEqual(['架空県架空市7-7', '00099999999'])
    await save()
    expect(server.now()).toMatchObject({ address: '架空県架空市7-7', phone: '00099999999', recordedBy: me })
  })
})

describe('UI-5-6（#1391）：知らせを読む前の、続けての押し・Enter で、別の職員の値を上書きしない（住所・電話番号。確かめの窓がない）', () => {
  /** もう一度押しても（detail 1・2）、欄の Enter（ブラウザは click の detail 0 を出す）でも送らず、フォーカスは知らせにある。 */
  async function expectNotSent(text: RegExp) {
    const count = server.sent.length
    for (const detail of [1, 2, 0]) {
      clock.now += 150
      const button = within(form()).getByRole('button', { name: '保存する' })
      button.focus()
      fireEvent.click(button, { detail })
      await settle()
      expect(server.sent, `続けての押し（detail ${detail}）が送られている`).toHaveLength(count)
      expect(document.activeElement?.textContent).toMatch(text)
    }
  }

  it('［保存されたか確かめる］が断られ、同じ場所が［保存する］に替わった直後', async () => {
    await start('contact')
    put('住所', '架空県架空市7-7')
    server.answer = 'lost'
    await save()
    server.answer = undefined
    server.add({ address: '架空県架空市9-9' })
    clock.now += 5_000
    click('保存されたか確かめる')
    await settle()
    await expectNotSent(/架空 看子が先に基本情報を変えました/)
    expect(server.now().address).toBe('架空県架空市9-9')
    await save()
    expect(server.now()).toMatchObject({ address: '架空県架空市7-7', recordedBy: me })
  })

  it('欄に打っている間に、印を付けた後の読み直しが終わった直後', async () => {
    await start('contact')
    put('住所', '架空県架空市7-7')
    const hold = deferred()
    server.holdRead = hold.promise
    server.add({ address: '架空県架空市9-9' })
    await addLink()
    field('住所').focus()
    hold.resolve()
    await settle()
    expect(document.activeElement, '打っている欄からフォーカスを奪わない').toBe(field('住所'))
    await expectNotSent(/架空 看子が基本情報を変えました/)
    expect(server.now().address).toBe('架空県架空市9-9')
  })
})

describe('UI-6-9（#1391）：知らせが面の外に隠れている間の［保存する］は受けず、知らせを見せる（面を下へ送って印を付けた後など）', () => {
  /** text を含む知らせだけを、画面の上の外に置く（jsdom は配置を計算しない）。 */
  const hide = (text: RegExp) => {
    const real = HTMLElement.prototype.getBoundingClientRect
    vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(function (this: HTMLElement) {
      return this.tabIndex === -1 && text.test(this.textContent ?? '') && this.textContent?.startsWith('注意') === true ? new DOMRect(0, -200, 500, 100) : real.call(this)
    })
  }

  it.each<[string, RegExp, () => Promise<void>]>([
    ['印を付けた後の読み直しで替わった', /架空 看子が基本情報を変えました/, async () => {
      server.add({ address: '架空県架空市9-9' })
      await addLink()
    }],
    ['断られた時に職員がほかの所にいて、知らせへ移らなかった', /架空 看子が先に基本情報を変えました/, async () => {
      server.add({ address: '架空県架空市9-9' })
      const hold = deferred()
      server.holdRead = hold.promise
      await save()
      screen.getByRole('button', { name: '同一人物の疑いの印を付ける' }).focus()
      hold.resolve()
      await settle()
    }],
  ])('%s', async (_, text, prepare) => {
    await start('contact')
    put('住所', '架空県架空市7-7')
    hide(text)
    await prepare()
    const count = server.sent.length
    await save()
    expect(server.sent, '見えていない知らせのまま送っている').toHaveLength(count)
    expect(document.activeElement?.textContent).toMatch(text)
    clock.now += 150
    click('保存する')
    await settle()
    expect(server.sent, '知らせへ送った直後の、続けての押しを受けている').toHaveLength(count)
    expect(server.now().address).toBe('架空県架空市9-9')
    await save()
    expect(server.now()).toMatchObject({ address: '架空県架空市7-7', recordedBy: me })
  })
})

describe('UI-6-9・UI-7-6・UI-7-9（#1391）：送った後のフォーカスは、結果の知らせへ移す', () => {
  it.each<[string, () => void, RegExp]>([
    ['409（別の職員が先に変えた）', () => server.add({ phone: '00099999999' }), /先に基本情報を変えました/],
    ['403（権限がない）', () => void (server.answer = () => problem(403, 'forbidden')), /この操作の権限がありません。/],
    ['400（入力の誤り）', () => void (server.answer = () => reply({ status: 400, errors: { name: ['氏名に使えない文字があります'], address: ['住所に使えない文字があります'] } }, 400)), /欄の近くの文を見て直してください。/],
    ['404', () => void (server.answer = () => problem(404, 'not-found')), /患者を開き直してください。/],
    ['500（結果が分からない）', () => void (server.answer = () => reply({}, 500)), /保存できたかどうか確かめられませんでした。/],
    ['応答がない（結果が分からない）', () => void (server.answer = 'lost'), /保存できたかどうか確かめられませんでした。/],
  ])('%s：連絡先の変更でも、氏名の訂正でも', async (_, prepare, text) => {
    await start('contact')
    put('住所', '架空県架空市7-7')
    prepare()
    within(form()).getByRole('button', { name: '保存する' }).focus()
    await save()
    expect(document.activeElement).not.toBe(document.body)
    expect(document.activeElement?.textContent).toMatch(text)
    click('やめる')

    server.answer = undefined
    open('identity')
    put('氏名', '架空 三郎')
    prepare()
    await correct()
    expect(document.activeElement).not.toBe(document.body)
    expect(document.activeElement?.textContent).toMatch(text)
  })

  it('応答を待つ間に職員がほかの所へ移っていたら、フォーカスを奪わない', async () => {
    await start('contact')
    put('住所', '架空県架空市7-7')
    server.add({ phone: '00099999999' })
    const hold = deferred()
    server.holdRead = hold.promise
    await save()
    const elsewhere = screen.getByRole('button', { name: '同一人物の疑いの印を付ける' })
    elsewhere.focus()
    hold.resolve()
    await settle()
    await notice(/先に基本情報を変えました/)
    expect(document.activeElement).toBe(elsewhere)
  })
})

describe('UI-6-7・UI-6-2（#1391）：断りの文', () => {
  it('結果が分からない後の確かめ直しで断られた：最初の送信は届いていた。先に保存されていたこともあると書き、保存していないとも、できたとも言い切らない', async () => {
    await start('contact')
    put('住所', '架空県架空市7-7')
    server.answer = 'dropped'
    await save()
    server.answer = undefined
    server.add({ phone: '00099999999' })
    click('保存されたか確かめる')
    await settle()
    const text = (await notice(/先に基本情報を変えました/)).textContent
    expect(text).toContain('その前に、さきほど送った内容が保存されていることもあります。いまの内容を確かめて、入れ直してください。')
    expect(document.body.textContent).not.toMatch(/保存していません|保存しました/)
    expect(field('電話番号').value).toBe('00099999999')
  })

  it.each([
    ['別の職員', colleague, /^架空 看子が先に基本情報を変えました（2026\/12\/28 10:02）。いまの内容を確かめて、入れ直してください。/],
    ['自分（別のタブ）', me, /^あなたが先に基本情報を変えています（2026\/12\/28 10:02。別のタブか、二度押しの可能性があります）。いまの内容を確かめてください。/],
    ['表示名が自分と同じ、別の職員', { ...me, staffId: 's-namesake' }, /^架空 事務が先に基本情報を変えました（2026\/12\/28 10:02）。いまの内容を確かめて、入れ直してください。/],
  ])('先に変えたのが%s：職員 ID で見分けて書く', async (_, by, text) => {
    await start('contact', { ...baseSession, staffId: me.staffId })
    put('住所', '架空県架空市7-7')
    server.add({ phone: '00099999999' }, by)
    await save()
    await notice(text)
  })

  it('自分の訂正の直後に、次の変更が断られた（変わったのは電話番号だけ）：帯2に前の「基本情報を訂正しました」を残さない', async () => {
    await start('identity')
    put('氏名', '架空 三郎')
    await correct()
    const band = () => screen.getByRole('region', { name: '開いている患者' }).textContent
    expect(band()).toContain('基本情報を訂正しました')
    open('contact')
    put('住所', '架空県架空市7-7')
    server.add({ phone: '00099999999' })
    await save()
    await notice(/先に基本情報を変えました/)
    expect(band()).not.toContain('基本情報を訂正しました')
  })
})

describe('UI-5-11・UI-6-7（#1391）：欄を開いている間に、ほかの操作の後の読み直しで版が替わった', () => {
  it('だれが変えたかを、押すボタンのすぐ上に出す。次に送ると消える', async () => {
    await start('contact')
    put('住所', '架空県架空市7-7')
    server.add({ address: '架空県架空市9-9' })
    await addLink()
    await notice(/^架空 看子が基本情報を変えました（.*）。いまの内容を確かめてください。入力は残っています。触っていない欄は、いまの内容に替えました。/)
    server.answer = () => problem(403, 'forbidden')
    await save()
    await notice(/この操作の権限がありません/)
    expect(screen.queryByText(/架空 看子が基本情報を変えました/)).toBeNull()
  })

  it('確かめの準備を待つ間に替わり、窓を開かなかった：進んでいないことと一緒に、理由（だれが変えたか）を出す', async () => {
    const hold = deferred()
    server.prepare = async () => {
      await hold.promise
      return reply({ results: [], truncated: false })
    }
    await start('identity')
    put('カナ', 'カクウ サブロウ')
    click('訂正の内容を確かめる')
    server.add({ birthDate: '1981-02-03' })
    await addLink()
    hold.resolve()
    await settle()
    expect(screen.queryByRole('dialog')).toBeNull()
    await notice(/^訂正の確かめへ進んでいません。/)
    await notice(/^架空 看子が基本情報を変えました/)
  })

  it('確かめの窓が出ている間に替わった：窓の「前 → 後」は、見せた中身のまま（触っていない欄を訂正として足さない）。［訂正する］は断られ、別の職員の直しは残る', async () => {
    await start('identity')
    put('氏名', '架空 三郎')
    const hold = deferred()
    server.holdRead = hold.promise
    server.add({ birthDate: '1981-02-03' })
    await addLink()
    click('訂正の内容を確かめる')
    const dialog = await screen.findByRole('dialog', { name: '訂正の内容を確かめてください' })
    hold.resolve()
    await settle()
    expect(within(dialog).getAllByRole('listitem').map((li) => li.textContent)).toEqual(['氏名：架空　太郎 → 架空　三郎'])
    click('訂正する', dialog)
    await settle()
    await notice(/先に基本情報を変えました/)
    expect(server.now()).toMatchObject({ name: '架空　太郎', birthDate: '1981-02-03' })
    expect(field('生年月日').value).toBe('1981/02/03')
  })
})

describe('UI-6-6（#1391）：確かめの準備の検索が 401・403 だった', () => {
  it('401：セッションが切れたことを枠へ伝え、確かめの窓を開かない', async () => {
    server.prepare = async () => new Response('', { status: 401 })
    await start('identity')
    put('カナ', 'カクウ サブロウ')
    click('訂正の内容を確かめる')
    await settle()
    expect(onUnauthorized).toHaveBeenCalledTimes(1)
    expect(screen.queryByRole('dialog')).toBeNull()
  })

  it('403：セッションを問い直す。ロック中でなければ、確かめられなかったと書いて訂正は止めない', async () => {
    server.prepare = async () => problem(403, 'forbidden')
    await start('identity')
    put('カナ', 'カクウ サブロウ')
    click('訂正の内容を確かめる')
    await settle()
    expect(onForbidden).toHaveBeenCalledTimes(1)
    expect(screen.getByRole('dialog', { name: '訂正の内容を確かめてください' }).textContent).toContain('同じ患者がいるかを確かめられませんでした。')
  })
})

it('試験の偽のサーバーの項目は、API の7項目と同じ', () => {
  expect(keys).toEqual([...identity, 'postalCode', 'address', 'phone'])
})
