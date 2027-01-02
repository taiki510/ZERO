// #1510 の実装で決めた振る舞いの試験（HZ-005）。受入テスト（compareKept.acceptance）が見ていない道だけを置く：
// 確かめの窓が出ている間に届いた候補、段の間の読み直し（成功・失敗・待つ間に決めた）、別の患者を読み込んでいる間に決めた［同じ人だった］、候補を閉じた後の行き先と知らせ、ロックで消えた登録の入力の知らせの種類、段の間の保険の知らせ。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import App from '../App'
import type { Session } from '../auth/session'
import { json, problem } from '../nextVisit/testkit'
import { CANDIDATE_CLOSED, registerLostText } from './compareStep'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

type Json = Record<string, unknown>
type Answer = Response | Promise<Response>

// ───────── 架空の患者：p-1 は候補、p-3 はその「同一人物の疑い」の相手 ─────────

const at = '2026-12-01T00:00:00Z'
const staff = { staffId: 's-1', displayName: '試験 事務' }
const p1 = { patientId: 'p-1', patientNumber: '12365', name: '試験　花子', nameKana: 'シケン　ハナコ', birthDate: '1990-02-02', age: 36, sex: 'female', hasSameKana: false, hasActiveIdentityLink: true }
const p3 = { patientId: 'p-3', patientNumber: '12399', name: '試験　桃子', nameKana: 'シケン　モモコ', birthDate: '1990-02-20', age: 36, sex: 'female' }
const ADDRESS = '架空県架空市花見台9-8-7'
const detail = (linked = true): Json => ({
  ...p1, demographicsVersion: { versionId: 'v-1', version: 1, changeKind: 'registration', recordedAt: at, recordedBy: staff }, postalCode: null, address: '架空県架空市本町1-1-1', phone: null, registeredAt: at, registeredBy: staff,
  pendingCorrectionReview: false, versions: [], identityLinkHistory: [], identityLinks: linked ? [{ linkId: 'l-1', otherPatient: p3, reason: '架空の理由', createdAt: at, createdBy: staff, removal: null }] : [],
})
const otherDetail = (): Json => ({ ...detail(false), ...p3, hasSameKana: false, hasActiveIdentityLink: false, address: '架空県架空市港町3-3-3' })
/** 取り消されて、レセコンとの確かめを待っている保険1件。 */
const insurances = (): Json => {
  const version = (n: number, changeKind: string, status: string, reason: string | null) => ({
    versionId: `i-${n}`, version: n, changeKind, status, reason, insurerNumber: '06000003', insuredSymbol: 'カクウ２', insuredNumber: '66001', insuredBranch: null, insuredRelationship: 'insured', payerNumber: null, recipientNumber: null,
    validFrom: '2020-04-01', validTo: '2099-03-31', reviewAcknowledgement: null, changedFields: [], recordedAt: at, recordedBy: staff,
  })
  const versions = [version(2, 'retracted', 'retracted', '二重に記録した'), version(1, 'created', 'active', null)]
  return { patientId: 'p-1', insurances: [{ insuranceId: 'i', kind: 'medical', currentVersion: versions[0], lastVerification: null, history: { versions, verifications: [] } }] }
}

const session: Session = {
  userId: 'doctor-01', tenantCode: 'kakuu-01', displayName: '試験 職員', roles: ['physician'], idleTimeoutSeconds: 600, environment: null,
  permissions: ['patient.basic.read', 'patient.register', 'patient.register.view', 'patient.duplicate_flag', 'patient.duplicate_flag.view', 'allergy.record.view', 'allergy.record', 'insurance.record.view', 'insurance.record', 'record.history.read', 'record.history.read.view'],
}

class Server {
  locked = false
  posts: string[] = []
  /** 候補の詳細の読み。 */
  detail: () => Answer = () => json(detail())
  /** ログインしている職員の権限と、候補の今日の受付の読み（権限を足した試験だけが読む）。 */
  permissions = session.permissions
  today: () => Answer = () => json({}, 404)
  /** 印を外す要求の答えと、患者を探した結果。 */
  removal: () => Answer = () => json({}, 200)
  results: Json[] = []
  /** 「同一人物の疑い」の相手の詳細の読み。 */
  other: () => Answer = () => json(otherDetail())
  /** 登録の1回目の答え。 */
  register: () => Answer = () => problem(409, 'duplicate-candidates', { candidates: [{ ...p1, lastVisitDate: null }], truncated: false, visitInfoAvailable: false })
  constructor() {
    vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      if ((init?.method ?? 'GET') !== 'GET' && !url.startsWith('/api/auth/')) this.posts.push(url)
      return this.answer(url, init?.method ?? 'GET')
    }))
  }
  answer(url: string, method: string): Answer {
    if (url === '/api/auth/session') return json(this.locked ? { locked: true, userId: session.userId, tenantCode: session.tenantCode } : { ...session, permissions: this.permissions })
    if (url === '/api/auth/lock') this.locked = true
    if (url === '/api/auth/login') {
      this.locked = false
      return json(session)
    }
    if (url.startsWith('/api/auth/')) return new Response(null, { status: 204 })
    if (this.locked) return problem(403, 'session-locked')
    if (url === '/api/patients' && method === 'POST') return this.register()
    if (url.endsWith('/removal')) return this.removal()
    if (url === '/api/patients/search') return json({ results: this.results, truncated: false })
    if (/^\/api\/patients\/p-1(\?.*)?$/.test(url)) return this.detail()
    if (/^\/api\/patients\/p-3(\?.*)?$/.test(url)) return this.other()
    if (url.startsWith('/api/patients/p-1/insurances')) return json(insurances())
    if (url.startsWith('/api/patients/p-1/encounters/today')) return this.today()
    return json({}, 404)
  }
  /** 次からの候補の読みを止める。戻り値で届ける。 */
  hold() {
    const waiting: ((r: Answer) => void)[] = []
    this.detail = () => new Promise<Response>((r) => void waiting.push(r))
    return {
      asked: () => waitFor(() => expect(waiting.length).toBeGreaterThan(0)),
      deliver: async (answer: () => Answer = () => json(detail())) => {
        this.detail = () => json(detail())
        await act(async () => waiting.splice(0).forEach((r) => r(answer())))
        await settle()
      },
    }
  }
}

const settle = () => act(async () => new Promise((r) => setTimeout(r, 20)))
const button = (name: string | RegExp, scope: HTMLElement = document.body) => within(scope).getByRole('button', { name })
const click = (name: string | RegExp, scope?: HTMLElement) => fireEvent.click(button(name, scope))
const change = (label: string, value: string, scope: HTMLElement = document.body) => fireEvent.change(within(scope).getByLabelText(label), { target: { value } })
const nav = () => screen.findByRole('navigation', { name: '業務の行き先' })
const stage = () => screen.queryByRole('region', { name: /登録の途中です/ })
const banner = () => screen.getByRole('region', { name: '開いている患者' })
const main = () => screen.getByRole('main')
/** 段の間は押せないボタン。 */
const contactButton = () => button('住所・電話番号を変更する') as HTMLButtonElement
const NAME = '氏名（漢字またはアルファベット）*'
const OPEN = '患者ID 0012365 を開いて確かめる（まだ登録しません）'
const DISCARD = '入力を捨てて移る'

const start = async (permissions: readonly string[] = []) => {
  const server = new Server()
  server.permissions = [...session.permissions, ...permissions]
  render(<App />)
  await nav()
  return server
}
const fill = async () => {
  click('新しい患者を登録する', await nav())
  await screen.findByLabelText(NAME)
  change(NAME, '試験 花子')
  change('氏名（カナ）*', 'シケン ハナコ')
  change('生年月日*', '19900202')
  change('住所', ADDRESS)
  fireEvent.click(screen.getByRole('radio', { name: '女' }))
}
const toStage = async () => {
  await fill()
  click('登録する')
  fireEvent.click(await screen.findByRole('button', { name: OPEN }))
  await screen.findByRole('region', { name: /登録の途中です/ })
  await settle()
}
const lockAndUnlock = async () => {
  click('ロック', screen.getByRole('banner'))
  const dialog = await screen.findByRole('dialog', { name: '画面ロック' })
  await settle()
  change('パスワード', 'dummy-password-for-test', dialog)
  change('ワンタイムコード', '000000', dialog)
  click('再認証', dialog)
  await nav()
  await settle()
}
/** 段の間に、同一人物の疑いの印を外す（終わると、開いている患者を読み直す）。 */
const removeLink = async () => {
  click('印を外す')
  const dialog = await screen.findByRole('dialog', { name: '同一人物の疑いの印を外す' })
  change('外す理由*', '架空の理由', dialog)
  click('印を外す', dialog)
}

afterEach(() => {
  cleanup()
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

describe('#1510（HZ-005）：候補を閉じる・残す', () => {
  it('候補の読み込み中に行き先を押したら（#1539：押した時点で読み込みをやめる）、移る前の確かめが出ている間に候補が届いても開かず、［入力を捨てて移る］の後にも残らない', async () => {
    const server = await start()
    await fill()
    click('登録する')
    const held = server.hold()
    fireEvent.click(await screen.findByRole('button', { name: OPEN }))
    await held.asked()
    click(/患者を探す/, await nav())
    await held.deliver()
    expect(stage(), '窓の後ろで候補が開いた').toBeNull()
    expect(screen.getByRole('button', { name: DISCARD }), '確かめの窓は出たまま').toBeTruthy()
    click(DISCARD)
    await settle()
    expect(screen.getByLabelText('患者ID')).toBeTruthy()
    expect(banner().textContent).not.toContain('0012365')
    expect(within(await nav()).queryByRole('button', { name: '基本情報' })).toBeNull()
  })

  it.each<[string, () => Promise<void>]>([
    ['［患者を探す］へ移った', async () => {
      click(/患者を探す/, await nav())
      click(DISCARD)
    }],
    ['［入力に戻る］を押した', async () => void click('入力に戻る')],
  ])('候補を読み込んでいる間に%s後に、開く理由を求める応答（403）が届いても、その候補の開く理由の窓を出さない', async (_name, leave) => {
    const server = await start()
    await fill()
    click('登録する')
    const held = server.hold()
    fireEvent.click(await screen.findByRole('button', { name: OPEN }))
    await held.asked()
    await leave()
    await settle()
    await held.deliver(() => problem(403, 'access-reason-required'))
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(main().textContent).not.toContain('読み込んでいます')
    expect(banner().textContent).not.toContain('0012365')
  })

  it.each([
    ['左の列の［過去の記録］', async () => click('過去の記録', await nav())],
    ['［過去の記録を見る］', () => click('過去の記録を見る')],
  ])('段の間に%sへ移ると、候補を閉じて患者を探す画面を出し、閉じたことを知らせて、患者IDの欄にフォーカスを置く。ほかの画面へ移れば、知らせは残らない', async (_name, press) => {
    await start()
    await toStage()
    await press()
    click(DISCARD)
    await settle()
    expect(main().textContent).toContain(CANDIDATE_CLOSED)
    expect(document.activeElement).toBe(screen.getByLabelText('患者ID'))
    expect(banner().textContent).not.toContain('0012365')
    click('同一人物の疑いの一覧', await nav())
    click(/患者を探す/, await nav())
    await settle()
    expect(main().textContent).not.toContain(CANDIDATE_CLOSED)
  })

  it('段の間に［患者を探す］へ移ったときは、頼んだ画面が出ているので、閉じたことを知らせない', async () => {
    await start()
    await toStage()
    click(/患者を探す/, await nav())
    click(DISCARD)
    await settle()
    expect(screen.getByLabelText('患者ID')).toBeTruthy()
    expect(main().textContent).not.toContain(CANDIDATE_CLOSED)
  })
})

describe('PR #1537 の必須（HZ-005・HZ-007・患者の識別）：別の患者を読み込んでいる間に［同じ人だった］と決める', () => {
  const SAME = '同じ人だった：登録をやめる'
  const LOADING = '患者の基本情報を読み込んでいます'
  /** 段の間に「同一人物の疑い」の相手を開こうとして、応答を待っている。戻り値で相手の応答を届ける。 */
  const openOther = async (server: Server) => {
    const waiting: ((r: Answer) => void)[] = []
    server.other = () => new Promise<Response>((r) => void waiting.push(r))
    click(/0012399/, banner())
    click(DISCARD)
    await waitFor(() => expect(waiting).toHaveLength(1))
    expect(stage(), '待つ間は段が残る').not.toBeNull()
    expect(main().textContent).toContain(LOADING)
    return { waiting, deliver: async (answer: Response) => {
      await act(async () => waiting.splice(0).forEach((r) => r(answer)))
      await settle()
    } }
  }
  /** 決めた患者（0012365）が、ふだんどおり記録できる形で開いたまま。 */
  const expectDecided = () => {
    expect(stage()).toBeNull()
    expect(banner().textContent).toContain('0012365')
    expect(contactButton().disabled).toBe(false)
    expect(main().textContent).toContain('登録をやめ、既にある患者（患者ID 0012365）を開いています')
    expect(main().textContent).not.toContain(LOADING)
    expect(document.body.textContent).not.toContain('患者を切り替えました')
    expect(screen.queryByRole('dialog')).toBeNull()
  }
  const answers: [string, () => Response][] = [
    ['200（開けた）', () => json(otherDetail())],
    ['403（開く理由が要る）', () => problem(403, 'access-reason-required')],
    ['500（読めなかった）', () => problem(500, 'internal-error')],
  ]

  it.each(answers)('後から相手の応答 %s が届いても、決めた患者のまま。書きかけも知らせも残り、理由の窓も失敗の知らせも出ない', async (_name, answer) => {
    const server = await start()
    await toStage()
    const other = await openOther(server)
    click(SAME)
    expectDecided()
    fireEvent.click(contactButton())
    change('住所', '架空県架空市書きかけ1-2-3')
    await other.deliver(answer())
    expect(banner().textContent).toContain('0012365')
    expect((screen.getByLabelText('住所') as HTMLInputElement).value).toBe('架空県架空市書きかけ1-2-3')
    expect(main().textContent).toContain('登録をやめ、既にある患者（患者ID 0012365）を開いています')
    expect(main().textContent).not.toContain('患者の基本情報を読み込めませんでした')
    expect(document.body.textContent).not.toContain('患者を切り替えました')
    expect(screen.queryByRole('dialog')).toBeNull()
  })

  it('開く理由を選んだ後の読み込みを待つ間に決めても、後から届いた相手に替わらない', async () => {
    const server = await start()
    await toStage()
    const other = await openOther(server)
    await other.deliver(problem(403, 'access-reason-required'))
    const dialog = await screen.findByRole('dialog')
    fireEvent.click(within(dialog).getAllByRole('radio')[0]!)
    click(/開く/, dialog)
    await waitFor(() => expect(other.waiting).toHaveLength(1))
    click(SAME)
    expectDecided()
    await other.deliver(json(otherDetail()))
    expectDecided()
  })

  it('対照（止めすぎない）：決めた後にもう一度相手を押せば、相手を開ける', async () => {
    const server = await start()
    await toStage()
    const first = await openOther(server)
    click(SAME)
    await first.deliver(json(otherDetail()))
    expectDecided()
    server.other = () => json(otherDetail())
    click(/0012399/, banner())
    await waitFor(() => expect(banner().textContent).toContain('患者を切り替えました：試験　桃子'))
    expect(main().textContent).not.toContain('登録をやめ、既にある患者')
  })

  it('相手を待つ間に頼んだ、決めた患者の読み直しは捨てない（印を外した後の内容が出る）', async () => {
    const server = await start()
    await toStage()
    // 印を外す窓を送ってから、相手を開き始める。外す応答は、相手を待つ間に届く
    const other = await (async () => {
      let removed: (r: Response) => void = () => undefined
      server.removal = () => new Promise<Response>((r) => void (removed = r))
      await removeLink()
      const opening = await openOther(server)
      return { ...opening, removed: () => act(async () => removed(json({}))) }
    })()
    const held = server.hold()
    await other.removed()
    await held.asked()
    click(SAME)
    await held.deliver(() => json(detail(false)))
    await screen.findByText('同一人物の疑いの印はありません。')
    await other.deliver(json(otherDetail()))
    expect(banner().textContent).toContain('0012365')
    expect(stage()).toBeNull()
  })

  it('相手を待つ間に届いた、決めた患者の今日の受付の読みの「開く理由が要る」は捨てず、決めたら決めた患者の理由の窓を出す', async () => {
    const server = await start(['appointment.manage.view'])
    const today: ((r: Response) => void)[] = []
    server.today = () => new Promise<Response>((r) => void today.push(r))
    await toStage()
    const other = await openOther(server)
    expect(today).toHaveLength(1)
    await act(async () => today.splice(0).forEach((r) => r(problem(403, 'access-reason-required'))))
    await settle()
    expect(screen.queryByRole('dialog'), '相手を開く途中は待たせる').toBeNull()
    click(SAME)
    const dialog = await screen.findByRole('dialog')
    expect(dialog.textContent).toContain('0012365')
    await other.deliver(problem(403, 'access-reason-required'))
    expect(screen.getAllByRole('dialog')).toEqual([dialog])
    expect(dialog.textContent).not.toContain('0012399')
  })

  it('相手の応答が当たった直後（描き直しの前）に押した［同じ人だった］は、相手を「既にある患者」と書かない', async () => {
    const server = await start()
    await toStage()
    const other = await openOther(server)
    await act(async () => {
      other.waiting.splice(0).forEach((r) => r(json(otherDetail())))
      await new Promise((r) => setTimeout(r, 20))
      expect(stage(), 'まだ描き直していない（この場面を作れている）').not.toBeNull()
      click(SAME)
    })
    await settle()
    expect(banner().textContent).toContain('0012399')
    expect(main().textContent).not.toContain('登録をやめ、既にある患者')
  })
})

describe('PR #1537 の推奨 R1：候補を閉じた知らせ', () => {
  it('別の患者を開けたら役目を終え、F2 で患者を探す画面に戻っても、もう出ない', async () => {
    const server = await start()
    server.results = [{ ...p3, hasSameKana: false, hasActiveIdentityLink: false, address: null, lastVisitDate: null }]
    await toStage()
    click('過去の記録', await nav())
    click(DISCARD)
    await settle()
    expect(main().textContent).toContain(CANDIDATE_CLOSED)
    change('患者ID', '12399')
    fireEvent.submit(screen.getByLabelText('患者ID').closest('form')!)
    fireEvent.click(await screen.findByRole('button', { name: /開く/ }))
    await waitFor(() => expect(banner().textContent).toContain('0012399'))
    fireEvent.keyDown(window, { key: 'F2' })
    await screen.findByLabelText('患者ID')
    expect(main().textContent).not.toContain(CANDIDATE_CLOSED)
  })
})

describe('#1510（HZ-005）：段の間の読み直し（同一人物の疑いの印を外した後）', () => {
  it('読み直しても、段も入力も残る', async () => {
    const server = await start()
    await toStage()
    server.detail = () => json(detail(false))
    await removeLink()
    await screen.findByText('同一人物の疑いの印はありません。')
    expect(stage()?.textContent).toContain(ADDRESS)
    expect(contactButton().disabled).toBe(true)
  })

  it('読み直しを待つ間に［同じ人だった］と決めたら、後から届いた応答で段は戻らない', async () => {
    const server = await start()
    await toStage()
    const held = server.hold()
    await removeLink()
    await held.asked()
    click('同じ人だった：登録をやめる')
    await held.deliver(() => json(detail(false)))
    await screen.findByText('同一人物の疑いの印はありません。')
    expect(stage()).toBeNull()
    expect(contactButton().disabled).toBe(false)
  })

  it('読み直しに失敗したら、候補を閉じて候補の一覧に戻る。登録の入力は残り、理由が出る', async () => {
    const server = await start()
    await toStage()
    server.detail = () => problem(500, 'internal-error')
    await removeLink()
    await screen.findByRole('button', { name: OPEN })
    expect(stage()).toBeNull()
    expect(main().textContent).toContain('患者の基本情報を読み込めませんでした')
    expect(main().textContent).toContain(ADDRESS)
    expect(banner().textContent).not.toContain('0012365')
  })
})

describe('#1510 受入条件5：ロックで登録の入力が消えたことの知らせ', () => {
  const notices = () => Object.values(registerLostText).filter((t) => main().textContent.includes(t))

  it('入力の途中・照らし合わせの段：まだ登録していないと書く。［この知らせを閉じる］で消え、フォーカスは見出しに移る', async () => {
    const server = await start()
    for (const prepare of [fill, toStage]) {
      await prepare()
      await lockAndUnlock()
      expect(notices()).toEqual([registerLostText.input])
      click('この知らせを閉じる')
      expect(notices()).toEqual([])
      expect(document.activeElement).not.toBe(document.body)
    }
    expect(server.posts.filter((u) => u !== '/api/patients' && !/\/(search|refresh)$/.test(u))).toEqual([])
  })

  it.each<[string, () => Answer]>([
    ['送っている間', () => new Promise<Response>(() => undefined)],
    ['登録できたか分からない（500）', () => problem(500, 'internal-error')],
    ['もう登録されている（409 request-id-reused）', () => problem(409, 'request-id-reused', {})],
  ])('%s：まだ登録していないとは書かず、患者を探して確かめるよう頼む', async (_name, answer) => {
    const server = await start()
    server.register = answer
    await fill()
    click('登録する')
    await settle()
    await lockAndUnlock()
    expect(notices()).toEqual([registerLostText.unclear])
  })

  it('登録の画面を開くと、知らせは消える。何も入れていなければ、知らせは出ない', async () => {
    await start()
    await fill()
    await lockAndUnlock()
    click('新しい患者を登録する', await nav())
    await screen.findByLabelText(NAME)
    expect(notices()).toEqual([])
    await lockAndUnlock()
    expect(notices()).toEqual([])
  })
})

describe('PR #1509 の画面の確認 R2：段の間の保険の知らせ', () => {
  it('段の間は、確かめ待ちがある事実だけを出し、できない確かめを頼まない。［同じ人だった］の後は頼む', async () => {
    await start()
    await toStage()
    await screen.findByText(/保険の訂正・取消があります（1件）。/)
    expect(main().textContent).not.toContain('レセコンの保険との食い違いを確かめてください')
    expect(button('保険・資格確認の節に移る')).toBeTruthy()
    click('同じ人だった：登録をやめる')
    await screen.findByText(/保険の訂正・取消があります（1件）：レセコンの保険との食い違いを確かめてください。/)
  })
})
