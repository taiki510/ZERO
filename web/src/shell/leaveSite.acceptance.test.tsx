// #1363（リスクA）の実装前の受入テスト：再読み込み・タブを閉じる・戻るのとき、画面の中の移動で止まる入力があるあいだだけ、ブラウザの確かめを出す。
// 実装より先に、実装者とは別に qa が書いた。照らしたもの：#1363 の受入条件と【画面の設計】（1節の対象の表、3節の 1・3・4）。UI-3-8・UI-6-3・HZ-110。
// ここにあるのは、問診の部品（questionnaires/testkit.test.tsx）で描ける画面の行と、枠（Workspace・App）の守り。ほかの行は、それぞれの画面の部品のある所に置いた：
//   診察（病名・目安・追記・依頼・保存の失敗）、過去の記録、結果への対応、文書、栄養指導、登録の候補と結果不明、受付・予約の段、保険
//   （どれも試験の名前に「#1363」が入っている）。実際のブラウザの窓は web/e2e/leave-site.e2e.ts。
// 業務の画面の名前と操作だけを使い、枠の中の作り（状態の持ち方・部品の口）には触れない（PR #1349 などで枠の周りが変わっても崩れないように）。
import { configure, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import { hanako, hanakoTyping, held, jiro, lockDialogOf, logInAs, loginForm, logOut, press as pressButton, reauthenticateAs, workspaceOf } from '../auth/userSwitchKit.test'
import { asAdmin, facilityRow, mulberry32, serveItems, standardRows } from '../questionnaires/itemsKit.test'
import { asClerk, callsTo, doctor, nav, once, openFromReception, openQuestionnaire, problem, questionnaire, reply, save, serve, show, visits, type EncounterKey, type Json, type Server } from '../questionnaires/testkit.test'
import { edit, goTo, serveItems as serveMeasurementItems, type as typeIn, usual } from '../records/measurementItemsKit.test'
import {
  clockAt, correctionPath, correctionTitle, dialogClosed, expectSays, field, loseAnswer, nurseA, openCorrection, openH, openP, physicianA, preinterview, press, reasonBox, servePreinterviews, submitName, type, type Kit,
} from '../records/preinterviewEditKit.test'
import { asksBeforeUnload, expectAsks, expectNoAsk } from '../testing/leaveSite.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

const typed = '架空の書きかけ'
const change = (target: HTMLElement, value: string) => fireEvent.change(target, { target: { value } })
const box = (name: string | RegExp) => screen.findByRole<HTMLInputElement>('textbox', { name })
const click = (name: string | RegExp) => fireEvent.click(screen.getByRole('button', { name }))
const go = async (name: string | RegExp) => fireEvent.click(await nav().findByRole('button', { name }))
const leaveDialog = () => screen.queryByRole('dialog', { name: '画面を移る前に確かめてください' })
const writes = (server: Server) => server.calls.filter((c) => c.method !== 'GET')
/** 前の答え方の前に、1つの口の答えを足す。 */
const before = (server: Server, answer: Server['first']) => {
  const rest = server.first
  server.first = (c) => answer(c) ?? rest(c)
}

// ---- テンプレートの偽のサーバー（record-templates.md 7節の形） ----

const templateItems: Json[] = [
  { section: 'subjective', kind: 'choice', body: null, label: '喫煙', selection: 'single', choices: ['なし', 'あり'], unit: null, decimalPlaces: null },
]
const templateOf = (templateId: string, scope: 'own' | 'tenant', target: string, name: string): Json => ({ templateId, scope, target, name, displayOrder: 1, active: true, revision: 1 })
const serveTemplates = (server: Server) =>
  before(server, (c) => {
    if (c.method !== 'GET') return undefined
    const target = c.query.get('target')
    const soap = templateOf('t-soap', 'own', 'physician_soap', '診察の型（架空）')
    const interview = templateOf('t-pre', 'own', 'preinterview_interview', '予診の型（架空）')
    const facility = templateOf('t-all', 'tenant', 'physician_soap', '医療機関の型（架空）')
    if (c.path === '/api/record-templates') return reply({ templates: target === 'physician_soap' ? [soap] : target === 'preinterview_interview' ? [interview] : [] })
    if (c.path === '/api/admin/record-templates') return reply({ templates: [facility] })
    if (c.path === '/api/record-templates/t-soap') return reply({ ...soap, items: templateItems })
    if (c.path === '/api/record-templates/t-pre') return reply({ ...interview, items: templateItems.map((i) => ({ ...i, section: 'interview' })) })
    if (c.path === '/api/admin/record-templates/t-all') return reply({ ...facility, items: templateItems })
    return undefined
  })

function serveNurse(): Kit {
  clockAt('2026-12-17T10:12:00')
  const kit = servePreinterviews([preinterview('pi-a', 'e-1', '2026-12-17T10:03:27', { 'i-pulse': '72', 'i-weight': '584.0' })])
  kit.server.at['e-1'].questionnaire = questionnaire('q-1')
  serveTemplates(kit.server)
  return kit
}
function serveDoctor(): Kit {
  clockAt('2026-12-17T10:12:00')
  const kit = servePreinterviews([], { me: doctor })
  serveTemplates(kit.server)
  return kit
}
const openExamination = async (e: EncounterKey = 'e-1') => {
  await openFromReception(e, '診察画面を開く')
  await screen.findByRole('heading', { name: new RegExp(`^診察\\s*対象：患者ID ${visits[e].number}`) })
  return box(/^S（患者の訴え）/)
}
const answerTemplate = async (name: string) => {
  click('テンプレート')
  const dialog = await screen.findByRole('dialog', { name: /^テンプレートを/ })
  fireEvent.click(await within(dialog).findByRole('option', { name: new RegExp(name) }))
  return within(dialog).findByRole('radio', { name: 'なし' })
}

// ---- 対象の表の行 ----

type Scene = {
  /** 画面を開いて、入力の前まで進める。返すのは、その画面の偽のサーバー。 */
  open: () => Promise<Server>
  /** 入力を1つ入れる。 */
  enter: () => Promise<unknown>
  /** 入力が残っていることを確かめる。 */
  kept: () => Promise<void> | void
  /** 入力をなくす（消す・元に戻す・捨てる）。 */
  undo: () => Promise<unknown>
}

const templateName = () => box('名前')
const scenes: Record<string, Scene> = {
  '予診（聞き取り）': {
    open: async () => {
      const kit = serveNurse()
      show(nurseA)
      await openP('e-1')
      return kit.server
    },
    enter: async () => change(await box('聞き取り'), typed),
    kept: async () => expect((await box('聞き取り')).value).toBe(typed),
    undo: async () => change(await box('聞き取り'), ''),
  },
  '問診（主訴）': {
    open: async () => {
      const server = serve({ 'e-1': questionnaire('q-1') })
      show(asClerk)
      await openQuestionnaire('e-1')
      await waitFor(async () => expect((await box('主訴')).value).toBe('のどが渇く'))
      return server
    },
    enter: async () => change(await box('主訴'), typed),
    kept: async () => expect((await box('主訴')).value).toBe(typed),
    undo: async () => change(await box('主訴'), 'のどが渇く'),
  },
  '患者の登録（入力の段）': {
    open: async () => {
      const server = serve()
      show({ ...asClerk, permissions: [...asClerk.permissions, 'patient.register'] })
      await go('新しい患者を登録する')
      return server
    },
    enter: async () => change(screen.getByLabelText('氏名（漢字またはアルファベット）*'), typed),
    kept: () => expect(screen.getByLabelText<HTMLInputElement>('氏名（漢字またはアルファベット）*').value).toBe(typed),
    undo: async () => change(screen.getByLabelText('氏名（漢字またはアルファベット）*'), ''),
  },
  '基本情報（直す段）': {
    open: async () => {
      const server = serve()
      show({ ...asClerk, permissions: [...asClerk.permissions, 'patient.register'] })
      await openFromReception('e-1', '患者を開く')
      await screen.findByRole('button', { name: '住所・電話番号を変更する' })
      return server
    },
    enter: async () => {
      click('住所・電話番号を変更する')
      change(await screen.findByLabelText('住所'), typed)
    },
    kept: () => expect(screen.getByLabelText<HTMLInputElement>('住所').value).toBe(typed),
    undo: async () => click('やめる'),
  },
  '記録のテンプレート（自分）': {
    open: async () => {
      const kit = serveDoctor()
      show(physicianA)
      await go('記録のテンプレート')
      await waitFor(async () => expect((await templateName()).value).toBe('診察の型（架空）'))
      return kit.server
    },
    enter: async () => change(await templateName(), typed),
    kept: async () => expect((await templateName()).value).toBe(typed),
    undo: async () => change(await templateName(), '診察の型（架空）'),
  },
  '医療機関のテンプレート': {
    open: async () => {
      const server = serve()
      serveTemplates(server)
      show(asAdmin)
      await go('医療機関のテンプレート')
      await waitFor(async () => expect((await templateName()).value).toBe('医療機関の型（架空）'))
      return server
    },
    enter: async () => change(await templateName(), typed),
    kept: async () => expect((await templateName()).value).toBe(typed),
    undo: async () => change(await templateName(), '医療機関の型（架空）'),
  },
  '問診の項目の設定（足す欄）': {
    open: async () => {
      const server = serveItems({}, [...standardRows(), facilityRow('tobacco', 'presence', 'たばこ', 10)])
      show(asAdmin)
      await go('問診の項目の設定')
      await screen.findByRole('region', { name: '項目を足す' })
      return server
    },
    enter: async () => change(within(screen.getByRole('region', { name: '項目を足す' })).getByRole('textbox', { name: '名前' }), typed),
    kept: () => expect(within(screen.getByRole('region', { name: '項目を足す' })).getByRole<HTMLInputElement>('textbox', { name: '名前' }).value).toBe(typed),
    undo: async () => change(within(screen.getByRole('region', { name: '項目を足す' })).getByRole('textbox', { name: '名前' }), ''),
  },
  '測定の項目の設定（範囲を変える）': {
    open: async () => {
      const server = serveMeasurementItems(usual())
      show(asAdmin)
      await goTo()
      return server
    },
    enter: async () => typeIn(await edit('脈拍'), '範囲の下限', '45'),
    kept: () => expect(within(screen.getByRole('group', { name: /を変える$/ })).getByRole<HTMLInputElement>('textbox', { name: /^範囲の下限/ }).value).toBe('45'),
    undo: async () => click('やめる'),
  },
  '予診の訂正の窓（予診から）': {
    open: async () => {
      const kit = serveNurse()
      show(nurseA)
      await openP('e-1')
      await openCorrection('pi-a')
      return kit.server
    },
    enter: async () => type(field(screen.getByRole('dialog'), '体重'), '58.4'),
    kept: () => expect(field(screen.getByRole('dialog'), '体重').value).toBe('58.4'),
    undo: discardCorrection,
  },
  '予診の訂正の窓（過去の記録から。理由だけ）': {
    open: async () => {
      const kit = serveNurse()
      show(nurseA)
      await openP('e-1')
      await openH()
      await openCorrection('pi-a')
      return kit.server
    },
    enter: async () => type(reasonBox(screen.getByRole('dialog')), typed),
    kept: () => expect(reasonBox(screen.getByRole('dialog')).value).toBe(typed),
    undo: discardCorrection,
  },
  'テンプレートの窓（予診から）': {
    open: async () => {
      const kit = serveNurse()
      show(nurseA)
      await openP('e-1')
      await answerTemplate('予診の型')
      return kit.server
    },
    enter: async () => void fireEvent.click(screen.getByRole('radio', { name: 'なし' })),
    kept: () => expect(screen.getByRole<HTMLInputElement>('radio', { name: 'なし' }).checked).toBe(true),
    undo: discardTemplate,
  },
  'テンプレートの窓（診察から）': {
    open: async () => {
      const kit = serveDoctor()
      show(physicianA)
      await openExamination()
      await answerTemplate('診察の型')
      return kit.server
    },
    enter: async () => void fireEvent.click(screen.getByRole('radio', { name: 'なし' })),
    kept: () => expect(screen.getByRole<HTMLInputElement>('radio', { name: 'なし' }).checked).toBe(true),
    undo: discardTemplate,
  },
}
async function discardCorrection(): Promise<void> {
  const dialog = screen.getByRole('dialog')
  press(dialog, 'やめる')
  press(dialog, '入力を捨てて閉じる')
  await dialogClosed(correctionTitle)
}
async function discardTemplate(): Promise<void> {
  const dialog = screen.getByRole('dialog')
  fireEvent.keyDown(within(dialog).getByRole('radio', { name: 'なし' }), { key: 'Escape' })
  fireEvent.click(await within(dialog).findByRole('button', { name: /捨てて閉じる$/ }))
  await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
}

describe('#1363 1節の対象の表・受入条件1・2（UI-3-8・HZ-110）：入力があるあいだだけ、再読み込み・閉じる・戻るでブラウザの確かめが出る', () => {
  it.each(Object.entries(scenes))('%s：開いただけでは出ない。入力すると出て、入力も画面もそのまま（自前の窓を出さず、何も送らない）。入力をなくすと出ない', async (name, scene) => {
    const server = await scene.open()
    await expectNoAsk(`${name}を開いただけ`)
    await scene.enter()
    await expectAsks(name)
    const sent = writes(server).length
    for (let i = 0; i < 3; i++) expect(asksBeforeUnload(), `${name}：${i + 1}回目に続けて離れようとしたとき`).toBe(true)
    await scene.kept()
    expect(leaveDialog()).toBeNull()
    expect(writes(server).length, `${name}：確かめのときに、画面から何かを送った`).toBe(sent)
    await scene.undo()
    await expectNoAsk(`${name}の入力をなくした後`)
  })
})

describe('#1363 受入条件1・2：保存・記録の後と、送っている間・結果が分からないとき', () => {
  it('予診：記録しているあいだと、記録に失敗した後は出て、記録し終えたら出ない', async () => {
    const kit = serveNurse()
    let answer: (r: Response) => void = () => undefined
    let fail = true
    before(kit.server, (c) => {
      if (c.method !== 'POST' || c.path !== '/api/encounters/e-1/preinterviews') return undefined
      if (fail) return problem(500, 'internal-error')
      return new Promise<Response>((r) => { answer = r })
    })
    show(nurseA)
    await openP('e-1')
    change(await box('聞き取り'), typed)
    // ボタンは form の外の、下に留めた帯にある。結果が分からない後は、同じ場所で［もう一度送って確かめる］に替わる（#1362）
    const recordButton = () => screen.getByRole<HTMLButtonElement>('button', { name: /^(予診を記録する|もう一度送って確かめる)$/ })
    const record = () => fireEvent.click(recordButton())
    record()
    await waitFor(() => expect(callsTo(kit.server, 'POST', /preinterviews$/)).toHaveLength(1))
    await waitFor(() => expect(recordButton().disabled).toBe(false))
    expect((await box('聞き取り')).value).toBe(typed)
    await expectAsks('予診の記録に失敗した後')
    fail = false
    record()
    await waitFor(() => expect(callsTo(kit.server, 'POST', /preinterviews$/)).toHaveLength(2))
    await expectAsks('予診を記録しているあいだ')
    answer(reply({ preinterviewId: 'pi-new', versionId: 'v-1', encounterStatus: 'pre_examined' }, 201))
    await expectSays('予診を記録しました。')
    await expectNoAsk('予診を記録した後')
  })

  it('問診：保存しているあいだは出て、保存し終えたら出ない', async () => {
    const server = serve({ 'e-1': questionnaire('q-1') })
    show(asClerk)
    await openQuestionnaire('e-1')
    change(await box('主訴'), typed)
    let deliver: () => void = () => undefined
    once(server, 'POST', /\/entries$/, (c) => new Promise<Response>((r) => { deliver = () => r(server.answer(c) as Response) }))
    save()
    await waitFor(() => expect(callsTo(server, 'POST', /\/entries$/)).toHaveLength(1))
    await expectAsks('問診を保存しているあいだ')
    deliver()
    await expectSays('書き写しを保存しました')
    await expectNoAsk('問診を保存した後')
  })

  it('診察：記録を保存できないあいだは出て、下書きに保存し終えたら出ない。ブラウザの確かめのために保存を送り始めない', async () => {
    const kit = serveDoctor()
    let broken = true
    let revision = 1
    before(kit.server, (c) => {
      if (c.method === 'POST' && c.path === '/api/encounters/e-1/records') return broken ? problem(500, 'internal-error') : reply({ recordId: 'r-1', revision: 1 }, 201)
      if (c.method === 'PUT' && c.path === '/api/records/r-1/draft') return reply({ revision: ++revision, lastDraftedAt: '2026-12-17T01:31:00Z', clinicalAtOutsideServiceDate: false })
      return undefined
    })
    show(physicianA)
    const s = await openExamination()
    await expectNoAsk('診察を開いただけ')
    change(s, typed)
    await expectAsks('診察の記録を書いた直後（自動の保存の前）')
    const sends = () => kit.server.calls.filter((c) => /\/(records|draft)$/.test(c.path) && c.method !== 'GET').length
    expect(sends(), '確かめのために保存を送り始めた').toBe(0)
    click('下書きを保存する')
    await waitFor(() => expect(sends()).toBeGreaterThan(0))
    // 500 は、サーバーで保存し終わっていることがある（#1521）
    expect((await screen.findAllByText(/保存できたか確かめられませんでした/)).length).toBeGreaterThan(0)
    await expectAsks('下書きを保存できたか分からない後')
    broken = false
    click('下書きを保存する')
    await screen.findByText(/保存しました/)
    await expectNoAsk('下書きを保存した後')
  })

  it('予診の訂正の窓：送っているあいだと、記録できたか分からないあいだは出る。記録し終えて閉じたら出ない', async () => {
    const kit = serveNurse()
    show(nurseA)
    await openP('e-1')
    const dialog = await openCorrection('pi-a')
    type(field(dialog, '体重'), '58.4')
    type(reasonBox(dialog), typed)
    loseAnswer(kit, correctionPath)
    press(dialog, submitName.correction)
    await expectAsks('訂正を送っているあいだ')
    await waitFor(() => expect(within(dialog).queryByRole('button', { name: 'もう一度送って確かめる' })).not.toBeNull())
    await expectAsks('訂正を記録できたか分からないあいだ')
    press(dialog, 'もう一度送って確かめる')
    await dialogClosed(correctionTitle)
    await expectNoAsk('訂正を記録し終えた後')
    expect(kit.of('pi-a').versions).toHaveLength(2)
  })
})

describe('#1363 受入条件3（NFR-036・HZ-110）：ロック・ログアウト・失効・利用者の切り替えでは、確かめを出さずに画面の内容を消す', () => {
  const chief = () => screen.queryByRole('textbox', { name: '主訴' })
  const gone = () => {
    expect(chief()).toBeNull()
    expect(document.body.textContent).not.toContain('架空　春子')
    expect(document.body.textContent).not.toContain('だるい')
  }

  it('［ロック］：ロック画面では出ない。同じ人が再認証した後も、入力がなければ出ない', async () => {
    const { auth } = await hanakoTyping()
    await expectAsks('問診の書きかけ')
    pressButton('ロック')
    await lockDialogOf(hanako)
    gone()
    await expectNoAsk('ロック画面')
    await reauthenticateAs(auth, held(hanako))
    await workspaceOf(hanako)
    expect(chief()).toBeNull()
    await expectNoAsk('再認証の後')
  })

  it('入力を捨ててログアウト：ログイン画面では出ない', async () => {
    await hanakoTyping()
    await expectAsks('問診の書きかけ')
    logOut()
    await loginForm()
    gone()
    await expectNoAsk('ログイン画面')
  })

  it('失効（401）：入力があっても止めず、ログイン画面では出ない', async () => {
    const { auth } = await hanakoTyping()
    await expectAsks('問診の書きかけ')
    auth.held = null
    save()
    await loginForm()
    gone()
    await expectNoAsk('失効の後のログイン画面')
  })

  it.each([
    ['別のタブで別の利用者がログインし、このタブのログイン画面から入る', async (auth: Awaited<ReturnType<typeof hanakoTyping>>['auth']) => {
      auth.held = held(jiro)
      save()
      await loginForm()
      await logInAs(auth, held(jiro))
    }],
    ['ロック画面で別の利用者が再認証する', async (auth: Awaited<ReturnType<typeof hanakoTyping>>['auth']) => {
      pressButton('ロック')
      await lockDialogOf(hanako)
      await reauthenticateAs(auth, held(jiro))
    }],
  ])('%s：ページの読み込み直しを頼む時点で出ない（前の利用者の入力を理由に「残る」を選ばせず、切り替えを止めない）', async (_, enter) => {
    const { auth, reloadPage } = await hanakoTyping()
    await expectAsks('問診の書きかけ')
    const asked: boolean[] = []
    reloadPage.mockImplementation(() => void asked.push(asksBeforeUnload()))
    await enter(auth)
    await waitFor(() => expect(asked).toEqual([false]))
    gone()
    await expectNoAsk('読み込み直しを待つ画面')
  })
})

// 主な防御（入力を黙って失わない・確かめを出しすぎない）を、操作の順番を変えて確かめる（design-and-verification.md 3.5）。
describe('#1363 1節「画面の中の移動で止まる条件と同じ条件」・HZ-110（順番を変えても成り立つ）', () => {
  it.each([1363, 13630, 20261228])('種 %i：予診・問診・受付一覧を行き来して書く・消す・残る・捨てるをどの順でしても、画面の中の移動で止まるときだけ、ブラウザの確かめも出る', async (seed) => {
    const random = mulberry32(seed)
    const pick = <T,>(xs: readonly T[]): T => xs[Math.floor(random() * xs.length)]!
    clockAt('2026-12-17T10:12:00')
    const kit = servePreinterviews([])
    for (const e of ['e-1', 'e-2', 'e-4'] as const) kit.server.at[e].questionnaire = questionnaire(`q-${e}`)
    show(nurseA)
    let at: '予診' | '問診' | '受付一覧' = '受付一覧'
    let dirty = false
    const log: string[] = []
    const done = new Set<string>()
    const input = () => (at === '予診' ? box('聞き取り') : box('主訴'))
    const empty = () => (at === '予診' ? '' : 'のどが渇く')
    /** 移る操作。入力があれば確かめの窓が出るので、残るか捨てるかを選ぶ。 */
    const leave = async (to: typeof at, move: () => void, stay: boolean) => {
      move()
      const dialog = leaveDialog()
      expect(dialog !== null, `画面の中の移動の確かめ（${log.join(' → ')}）`).toBe(dirty)
      if (dialog !== null) fireEvent.click(within(dialog).getByRole('button', { name: stay ? 'この画面に残る' : '入力を捨てて移る' }))
      if (dialog !== null && stay) return
      at = to
      dirty = false
    }
    const ops: Record<string, () => Promise<void>> = {
      '受付から予診': async () => {
        if (at !== '受付一覧') return
        await openP(pick(['e-1', 'e-2', 'e-3', 'e-4'] as const))
        at = '予診'
      },
      '受付から問診': async () => {
        if (at !== '受付一覧') return
        await openQuestionnaire(pick(['e-1', 'e-2', 'e-4'] as const))
        await waitFor(async () => expect((await box('主訴')).value).toBe('のどが渇く'))
        at = '問診'
      },
      書く: async () => {
        if (at === '受付一覧') return
        change(await input(), `${typed}${log.length}`)
        dirty = true
      },
      消す: async () => {
        if (at === '受付一覧') return
        change(await input(), empty())
        dirty = false
      },
      移ろうとして残る: async () => {
        if (at === '受付一覧' || !dirty) return
        const was = (await input()).value
        await leave('受付一覧', () => fireEvent.click(nav().getByRole('button', { name: '受付一覧' })), true)
        expect((await input()).value).toBe(was)
      },
      捨てて受付へ: async () => {
        if (at === '受付一覧') return
        await leave('受付一覧', () => fireEvent.click(nav().getByRole('button', { name: '受付一覧' })), false)
        await screen.findByRole('table', { name: /本日の受付/ })
      },
    }
    const names = Object.keys(ops)
    // 乱数の列に、守りたい順番（書いて残り、捨てて別の受付で書き直す）を必ず足す
    const fixed = ['捨てて受付へ', '受付から予診', '書く', '移ろうとして残る', '捨てて受付へ', '受付から問診', '書く', '消す', '書く', '捨てて受付へ']
    for (const name of [...Array.from({ length: 16 }, () => pick(names)), ...fixed]) {
      const was = at
      log.push(name)
      await ops[name]!()
      const acted = name.startsWith('受付から') ? was === '受付一覧' : was !== '受付一覧'
      if (acted) done.add(name)
      const where = `種 ${seed}：${log.join(' → ')}`
      if (dirty) await expectAsks(where)
      else await expectNoAsk(where)
    }
    expect([...done].sort()).toEqual([...names].sort())
  }, 60000)
})
