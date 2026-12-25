// #546（問診の画面。リスクA）の実装前の受入テスト：操作の途中で患者を切り替えたとき・取り違えを直す操作が断られたとき
// （docs/specs/questionnaire-intake.md 6.2・9節・17.1・17.7・17.10・17.11。HZ-006・HZ-007・HZ-601・HZ-605〜608）。
// PR #1118 の実装前の確かめ（臨床安全）が足りないとした4点と、2回目の1点目（結果が分からない操作が残ったままの切り替え。【画面の設計】のコメント 3-C）。qa が書いた。P1 は架空 春子（受付 E1）、P2 は架空 栄子（受付 E2）。
// 問診のない受付への最初の添付は、作成と添付を1つにした要求（6.2a）。画像を移すのは、今までどおり作ってから続ける2つの要求（6.10）。PR #1125 の動作確認 M1 の後に、qa が合わせた。
import { act, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import {
  ack, answer, asClerk, asDoctor, asNurse, callsTo, clerk, disabled, entry, footButton, group, holder, image, jst, look, nav, nurse, once, openConfirm, openExam, openQuestionnaire, penicillin, problem, questionnaire, reply, revoked, run, save, segment, serve, show,
  shownImages, state, strip, unansweredOf, urlsOfImage, type Call, type EncounterKey, type Json, type Server,
} from './testkit.test'

const p2Answers = [answer('allergies', 'yes', '架空軟膏Z（かぶれ）')]
const q1 = () => questionnaire('q-1', penicillin, { images: [image('img-p1'), image('img-p1b')] })
const q2 = () => questionnaire('q-2', p2Answers, { images: [image('img-p2')] })
const content = /\/content$/
const read = /^\/api\/encounters\/[^/]+\/questionnaire$/
const create = /^\/api\/encounters\/[^/]+\/questionnaires$/
const firstImage = /^\/api\/encounters\/[^/]+\/questionnaires\/images$/
const main = () => screen.getByRole('main')
const chief = () => screen.getByRole('textbox', { name: '主訴' }) as HTMLInputElement
const allergyDetail = () => (group('アレルギー').getByRole('textbox') as HTMLInputElement).value
const type = (field: HTMLElement, value: string) => fireEvent.change(field, { target: { value } })
const inputs = () => [...document.querySelectorAll('input,textarea')].map((i) => (i as HTMLInputElement).value).join('｜')
const posts = (server: Server) => server.calls.filter((c) => c.method === 'POST')
const imageResponse = (id: string) => new Response(new Uint8Array(Number(image(id).byteSize)), { status: 200, headers: { 'Content-Type': 'image/png' } })
/** 続きの要求や読み直しが出る間を置く。 */
const settle = () => act(async () => new Promise((r) => setTimeout(r, 50)))

/** 帯2・見比べる患者・書き写し・画像・確認の状態が、そろって P2 のもの。 */
function expectOnlyP2() {
  expect(screen.getByRole('region', { name: '開いている患者' }).textContent).toContain('栄子')
  expect(strip().textContent).toContain('0000104')
  expect(main().textContent).not.toContain('春子')
  expect(allergyDetail()).toBe('架空軟膏Z（かぶれ）')
  expect(state().textContent).toContain('未確認')
  expect(shownImages()).toEqual(['img-p2'])
  expect(screen.queryByRole('dialog')).toBeNull()
}

// ---- 取り違えを直す4つの操作 ----

const waitingImage = { imageId: 'img-m', kind: 'questionnaire', mediaType: 'image/png', width: 1240, height: 1754, removedAt: jst('10:08'), removedBy: clerk, reason: null, disposition: 'awaiting_transfer' }
/** 結び付けを待つ問診 q-9（架空降圧薬Y）を置く。 */
function putWaiting(server: Server, changeNumber = 6) {
  const unlinked = { questionnaireId: 'q-9', changeNumber, unlinkedAt: jst('10:12'), unlinkedBy: nurse, reason: '受付の取り違え', disposition: 'awaiting_relink' }
  server.unlinkedList = [{ ...unlinked, imageCount: 1, hasEntry: true }]
  server.unlinkedDetail = {
    'q-9': { ...unlinked, provenance: 'patient-reported', entry: entry([answer('current_medications', 'yes', '架空降圧薬Y')]), images: [image('img-w1')], unansweredStandardKinds: ['chief_complaint', 'onset', 'allergies'] },
  }
}
const tick = (dialog: HTMLElement) => {
  if (!ack(dialog).checked) fireEvent.click(ack(dialog))
}

type Fix = {
  readonly path: RegExp
  readonly opener: string
  readonly title: string
  readonly button: string
  /** 結果が分からないときに、実行のボタンと置き換わるボタン（【画面の設計】のコメント 3-C）。 */
  readonly check: string
  /** 操作の前のサーバー（受付 e の問診と、待っている問診・画像）。 */
  readonly put: (server: Server, e: EncounterKey) => void
  /** 窓の中で、実行を押せるところまで選ぶ・入れる。 */
  readonly fill: (dialog: HTMLElement) => Promise<void> | void
  readonly done: () => Response
  /** 済んだと読める文。 */
  readonly finished: RegExp
}
const fixes: Record<'画像を取り除く' | '結び付けを取り消す' | '結び付け直す' | '画像を移す', Fix> = {
  画像を取り除く: {
    path: /\/removal$/, opener: 'この画像を取り除く', title: '画像を取り除く', button: '画像を取り除く', check: '取り除かれたか確かめる',
    put: (server, e) => void (server.at[e].questionnaire = q1()),
    fill: (dialog) => void fireEvent.click(within(dialog).getByRole('radio', { name: /^別の患者のもの/ })),
    done: () => reply({ changeNumber: 4 }, 201), finished: /画像を取り除きました/,
  },
  結び付けを取り消す: {
    path: /\/unlink$/, opener: '結び付けを取り消す', title: '問診の結び付けを取り消す', button: '結び付けを取り消す', check: '取り消されたか確かめる',
    put: (server, e) => void (server.at[e].questionnaire = q1()),
    fill: (dialog) => void type(within(dialog).getByRole('textbox', { name: /^理由/ }), '受付の取り違え'),
    done: () => reply({ changeNumber: 4 }, 201), finished: /取り消しました|この受付から取り消した問診/,
  },
  結び付け直す: {
    path: /\/questionnaire-links$/, opener: '結び付けを待つ問診から選ぶ', title: '問診を結び付ける', button: '問診を結び付ける', check: '結び付いたか確かめる',
    put: (server) => putWaiting(server),
    fill: async (dialog) => {
      fireEvent.click(await within(dialog).findByRole('option', { name: /受付の取り違え/ }))
      await look(1, dialog)
      tick(dialog)
    },
    done: () => reply({ linkNumber: 2, changeNumber: 7 }, 201), finished: /問診を結び付けました/,
  },
  画像を移す: {
    path: /\/image-transfers$/, opener: '取り除いた画像から移す', title: '取り除いた画像を、この問診に移す', button: 'この問診へ移す', check: '移されたか確かめる',
    put: (server, e) => {
      server.at[e].questionnaire = e === 'e-1' ? q1() : q2()
      server.misfiled = [waitingImage]
    },
    fill: async (dialog) => {
      fireEvent.click(await within(dialog).findByRole('option', { name: /10:08/ }))
      fireEvent.load(await within(dialog).findByRole('img', { name: /移す画像/ }))
      await waitFor(() => expect(ack(dialog).disabled).toBe(false))
      tick(dialog)
    },
    done: () => reply({ imageId: 'img-late', changeNumber: 4, width: 8, height: 8, mediaType: 'image/png' }, 201), finished: /画像を移しました/,
  },
}
type FixName = keyof typeof fixes
const fixNames = Object.keys(fixes) as FixName[]

const openFix = async (f: Fix) => {
  // 画像を出してから（取り除く画像を見ている状態。画像のない受付では待たない）
  if (f.path.test('/removal')) await look(1)
  fireEvent.click(await screen.findByRole('button', { name: f.opener }))
  return screen.findByRole('dialog', { name: f.title })
}
/** 窓を開き、実行を押せるようにする。 */
const ready = async (f: Fix) => {
  const dialog = await openFix(f)
  await f.fill(dialog)
  expect(disabled(run(dialog, f.button))).toBe(false)
  return dialog
}
/** 断られた後にもう一度送る：窓が残っていればその実行のボタン、閉じていれば開き直して押す。 */
async function pressAgain(f: Fix) {
  const dialog = screen.queryByRole('dialog', { name: f.title }) ?? (await openFix(f))
  if (disabled(run(dialog, f.button))) await f.fill(dialog)
  fireEvent.click(run(dialog, f.button))
}
function pickFile() {
  const input = document.querySelector('input[type="file"]')
  expect(input, '画像を選ぶ input（type=file）が画面にない').not.toBeNull()
  fireEvent.change(input!, { target: { files: [new File([new Uint8Array(10)], 'scan.png', { type: 'image/png' })] } })
}
const transfer = async () => void fireEvent.click(run(await ready(fixes.画像を移す), 'この問診へ移す'))

describe('V-QI-05・HZ-006・HZ-007（17.10）：取り違えを直す操作の応答が、P2 を開いた後に届いたら捨てる（P2 の画面に完了も誤りも出さず、P2 の問診は変わらない）', () => {
  const arrivals: [string, (f: Fix) => Response | null][] = [
    ['成功', (f) => f.done()],
    ['409 questionnaire-changed', () => problem(409, 'questionnaire-changed', { changeNumber: 9 })],
    ['通信の失敗', () => null],
  ]
  it.each(fixNames.flatMap((name) => arrivals.map(([label, make]) => [name, label, make] as const)))('%s（%s）', async (name, _, make) => {
    const f = fixes[name]
    const server = serve({ 'e-2': q2() })
    f.put(server, 'e-1')
    const held = holder()
    server.first = (c) => (c.method === 'POST' && f.path.test(c.path) ? held.hold(c) : undefined)
    show(asNurse)
    await openQuestionnaire('e-1')
    fireEvent.click(run(await ready(f), f.button))
    await waitFor(() => expect(held.pending).toHaveLength(1))
    // 止めた要求は P1 のもの
    expect(held.pending[0]!.call.body.patientId).toBe('p-1')
    // 送信中の窓は閉じられない作りもあるので、窓が残っていても左の列から移る
    await act(async () => fireEvent.click(nav().getByRole('button', { name: '受付一覧', hidden: true })))
    await openQuestionnaire('e-2')
    await waitFor(() => expect(shownImages()).toEqual(['img-p2']))
    expectOnlyP2()
    const before = document.body.textContent
    const response = make(f)
    if (response === null) await held.fail()
    else await held.deliver(0, () => response)
    await settle()
    expect(document.body.textContent).toBe(before)
    expect(document.body.textContent).not.toMatch(f.finished)
    expectOnlyP2()
    expect(posts(server)).toHaveLength(1)
  })
})

describe('V-QI-05・HZ-006・HZ-007（17.8・17.10）：診察画面でも、P1 の問診と画像の応答が P2 を開いた後に届いたら捨てる', () => {
  const orders = () => screen.getByRole('region', { name: '今回の指示' })

  it.each([['P2 に問診がある', true], ['P2 に問診がない', false]])('問診のまとまりの最初の読み（%s）：P2 のまとまりにも、処方の申告の行にも、P1 の申告が出ない', async (_, has) => {
    const server = serve({ 'e-1': q1(), 'e-2': has ? q2() : null })
    const held = holder()
    server.first = (c) => (read.test(c.path) && c.path.includes('e-1') ? held.hold(c) : undefined)
    show(asDoctor)
    await openExam('e-1')
    await waitFor(() => expect(held.pending).toHaveLength(1))
    const area = await openExam('e-2')
    const own = async () => {
      if (has) {
        await waitFor(() => expect(segment(area, 'アレルギー（申告）')).toContain('架空軟膏Z'))
        expect(orders().textContent).toMatch(/患者の申告：\s*アレルギー\s*あり\s*架空軟膏Z/)
      } else {
        await waitFor(() => expect(area.textContent).toContain('この受付に問診はありません。'))
        expect(orders().textContent).not.toContain('患者の申告：')
      }
    }
    await own()
    await held.deliver(0, () => reply({ patientId: 'p-1', encounterId: 'e-1', questionnaire: q1(), unlinkedFromThisEncounter: [], openToken: 'open-e-1' }))
    await settle()
    expect(area.isConnected).toBe(true)
    await own()
    expect(document.body.textContent).not.toContain('ペニシリン')
  })

  it('［問診票を見る］の画像：P2 の窓を開いている間に P1 の画像が届いても、P2 の窓に出さない（P2 の画像が届く前も後も）', async () => {
    const server = serve({ 'e-1': { ...q1(), images: [image('img-p1')] }, 'e-2': q2() })
    const held = holder()
    server.first = (c) => (content.test(c.path) ? held.hold(c) : undefined)
    const open = async (e: EncounterKey) => {
      const area = await openExam(e)
      fireEvent.click(await within(area).findByRole('button', { name: '問診票を見る' }))
      return screen.findByRole('dialog', { name: '問診票を見る' })
    }
    show(asDoctor)
    const first = await open('e-1')
    await waitFor(() => expect(held.pending).toHaveLength(1))
    fireEvent.click(within(first).getByRole('button', { name: '閉じる' }))
    const dialog = await open('e-2')
    await waitFor(() => expect(held.pending).toHaveLength(2))
    await held.deliver(0, () => imageResponse('img-p1'))
    expect(shownImages()).toEqual([])
    await held.deliver(0, () => imageResponse('img-p2'))
    await waitFor(() => expect(shownImages()).toEqual(['img-p2']))
    for (const text of ['栄子', '0000104', '架空軟膏Z']) expect(dialog.textContent).toContain(text)
    for (const text of ['春子', 'ペニシリン']) expect(dialog.textContent).not.toContain(text)
    for (const url of urlsOfImage('img-p1')) expect(revoked.has(url)).toBe(true)
  })
})

describe('HZ-601・HZ-007（6.2・6.2a・17.7）：問診のない P1 での操作の途中で P2 を開いても、P2 に書かない', () => {
  /** 止める要求（添付は作成と添付を1つにした要求、移すは問診の作成）と、その後に続く要求（添付にはない）。 */
  const flows: [string, () => Promise<void> | void, RegExp, RegExp | null][] = [['画像の添付（1つの要求）', pickFile, firstImage, null], ['画像を移す（作成と続きの要求）', transfer, create, /\/image-transfers$/]]

  it('切り替えなければ、作った問診に移す（1つの操作に見せる）', async () => {
    const server = serve()
    server.misfiled = [waitingImage]
    show(asClerk)
    await openQuestionnaire('e-2')
    await transfer()
    await waitFor(() => expect(callsTo(server, 'POST', /\/image-transfers$/)).toHaveLength(1))
    expect(callsTo(server, 'POST', create).map((c) => [c.path, c.body.patientId])).toEqual([['/api/encounters/e-2/questionnaires', 'p-2']])
    const [sent] = callsTo(server, 'POST', /\/image-transfers$/)
    expect(sent!.path).toBe('/api/questionnaires/q-new-1/image-transfers')
    expect(sent!.body).toMatchObject({ patientId: 'p-2', encounterId: 'e-2', expectedChangeNumber: 1, sourceImageId: 'img-m' })
  })

  it.each(flows.flatMap(([name, ...rest]) => [[name, 'P2 に問診がある', true, ...rest], [name, 'P2 にも問診がない', false, ...rest]] as const))(
    '%s（%s）：P1 の問診を作る要求の応答を待つ間に P2 を開くと、応答が届いても、P2 の患者・受付・問診を指す書き込みは1件も出ない',
    async (_, __, has, start, stopped, next) => {
      const server = serve({ 'e-2': has ? q2() : null })
      server.misfiled = [waitingImage]
      const held = holder()
      server.first = (c) => (c.method === 'POST' && stopped.test(c.path) ? held.hold(c) : undefined)
      show(asClerk)
      await openQuestionnaire('e-1')
      await screen.findByText('この受付に問診はありません。')
      await start()
      await waitFor(() => expect(held.pending).toHaveLength(1))
      expect(targetOf(held.pending[0]!.call)).toEqual({ patientId: 'p-1', encounterId: 'e-1' })
      await act(async () => fireEvent.click(nav().getByRole('button', { name: '受付一覧', hidden: true })))
      await openQuestionnaire('e-2')
      if (has) await waitFor(() => expect(shownImages()).toEqual(['img-p2']))
      else await screen.findByText('この受付に問診はありません。')
      const before = document.body.textContent
      await held.deliver(0, () => {
        if (next === null) {
          server.at['e-1'].questionnaire = questionnaire('q-late', null, { changeNumber: 2, images: [image('img-late')], lastChangeKind: 'image_attached' })
          return reply({ questionnaireId: 'q-late', imageId: 'img-late', changeNumber: 2, width: 1240, height: 1754, mediaType: 'image/png' }, 201)
        }
        server.at['e-1'].questionnaire = questionnaire('q-late', null, { changeNumber: 1, lastChangeKind: 'linked' })
        return reply({ questionnaireId: 'q-late', changeNumber: 1 }, 201)
      })
      await settle()
      // 1つの要求の後には何も送らない。続きのある操作で続きを送るなら、作った P1 の問診へ、P1 の患者・受付の名指しでだけ（送らずに捨ててもよい）
      if (next === null) expect(posts(server)).toHaveLength(1)
      else
        for (const c of posts(server).slice(1)) {
          expect(c.path).toMatch(next)
          expect(c.path).toContain('/q-late/')
          expect(targetOf(c)).toEqual({ patientId: 'p-1', encounterId: 'e-1' })
        }
      expect(server.calls.filter((c) => c.path.includes('img-late'))).toEqual([])
      expect(server.at['e-2'].questionnaire).toEqual(has ? q2() : null)
      expect(document.body.textContent).toBe(before)
      if (has) expectOnlyP2()
      else {
        expect(main().textContent).toContain('この受付に問診はありません。')
        expect(shownImages()).toEqual([])
        expect(screen.queryByRole('dialog')).toBeNull()
      }
    },
  )
})

// ---- 結果が分からない操作が残ったままの切り替え（3-C） ----

/** 3-C の文（「画像を添付できたか確かめられませんでした。…」など、操作ごと）と、［…か確かめる］のボタン（窓の下に隠れたものも）。 */
const unknownText = /たか確かめられませんでした/
const checkButtons = () => screen.queryAllByRole('button', { name: /か確かめる$/, hidden: true }).map((b) => b.textContent)
const requestIds = (calls: readonly Call[]) => calls.map((c) => c.body.requestId ?? c.query.get('requestId'))
/** 要求が名指しする患者と受付。受付は、本文・クエリになければパスのもの。 */
const targetOf = (c: Call) => ({ patientId: c.body.patientId ?? c.query.get('patientId'), encounterId: c.body.encounterId ?? c.query.get('encounterId') ?? /^\/api\/encounters\/([^/]+)\//.exec(c.path)?.[1] ?? null })

/** 結果が分からない操作が P1 の画面に残っているところから、左の列で受付一覧へ移り、P2 の問診を開く。 */
async function switchToP2(has: boolean) {
  await act(async () => fireEvent.click(nav().getByRole('button', { name: '受付一覧', hidden: true })))
  await openQuestionnaire('e-2')
  if (has) await waitFor(() => expect(shownImages()).toEqual(['img-p2']))
  else await screen.findByText('この受付に問診はありません。')
  await settle()
}
/** P1 の操作の知らせも「確かめる」のボタンも、P2 の画面に残っていない。 */
function expectDiscarded(has: boolean) {
  expect(checkButtons()).toEqual([])
  expect(document.body.textContent).not.toMatch(unknownText)
  if (has) expectOnlyP2()
  else {
    expect(strip().textContent).toContain('0000104')
    expect(main().textContent).not.toContain('春子')
    expect(shownImages()).toEqual([])
    expect(screen.queryByRole('dialog')).toBeNull()
  }
}
/** P2 への書き込みは止められていない：操作のボタンが押せ、書くと P2 の患者・受付・問診へ、新しい requestId で送る。 */
async function expectP2Writable(server: Server, has: boolean) {
  const before = [...posts(server)]
  const buttons = has ? ['画像を添付する', 'この画像を取り除く', '結び付けを取り消す', '取り除いた画像から移す'] : ['問診票の画像を添付する', '書き写しだけで始める', '結び付けを待つ問診から選ぶ', '取り除いた画像から移す']
  for (const name of buttons) expect(disabled(screen.getByRole('button', { name })), name).toBe(false)
  if (has) {
    expect(disabled(footButton('確認済みにする'))).toBe(false)
    type(chief(), '栄子の主訴')
    save()
    await screen.findByText(/書き写しを保存しました/)
  } else {
    pickFile()
    await screen.findByText(/画像を添付しました/)
  }
  const added = posts(server).slice(before.length)
  expect(added.map((c) => c.path)).toEqual([has ? '/api/questionnaires/q-2/entries' : '/api/encounters/e-2/questionnaires/images'])
  expect(targetOf(added[0]!)).toEqual({ patientId: 'p-2', encounterId: 'e-2' })
  for (const id of requestIds(added)) expect(requestIds(before)).not.toContain(id)
}

/** 結果が分からなくなる操作（P1 の問診に対するもの）。fixes の4つに、添付と確認済みにするを足す。 */
type Unknown = { readonly path: RegExp; readonly check: string; readonly put: (server: Server) => void; readonly start: () => Promise<void> | void; readonly title: string | null }
const unknowns: [string, Unknown][] = [
  ['画像を添付する', { path: /\/images$/, check: '添付されたか確かめる', title: null, put: (s) => void (s.at['e-1'].questionnaire = q1()), start: pickFile }],
  [
    '確認済みにする',
    {
      path: /\/confirmations$/, check: '確認済みになったか確かめる', title: '問診を確認済みにする', put: (s) => void (s.at['e-1'].questionnaire = q1()),
      start: async () => {
        await look(1)
        await look(2)
        const dialog = await openConfirm()
        tick(dialog)
        fireEvent.click(run(dialog, '確認済みにする'))
      },
    },
  ],
  ...fixNames.map((name): [string, Unknown] => {
    const f = fixes[name]
    return [name, { path: f.path, check: f.check, title: f.title, put: (s) => f.put(s, 'e-1'), start: async () => void fireEvent.click(run(await ready(f), f.button)) }]
  }),
]

describe('HZ-006・HZ-007・HZ-601（3-C）：結果が分からない操作が残ったまま P2 を開いたら、その操作を捨てる（P2 に書かず、P2 の操作も止めない）', () => {
  /** 窓の操作は、窓を開いたままの切り替えと、［閉じる］を押して画面Q の先頭に文が残ったところからの切り替えの両方。 */
  const cases = unknowns.flatMap(([name, u]): [string, string, Unknown, boolean][] => (u.title === null ? [[name, 'ボタンが出たまま', u, false]] : [[name, '窓を開いたまま', u, false], [name, '窓を［閉じる］で閉じた後', u, true]]))
  it.each(cases)(
    '%s（%s）：P1 で通信が切れて「確かめる」のボタンが出ているところから P2 を開くと、P2 の画面に P1 の知らせもボタンも残らず、新しい書き込みの要求が1件も出ない。P2 への書き込みは止まらない。P1 に戻っても残っていない',
    async (_, __, u, close) => {
      const server = serve({ 'e-2': q2() })
      u.put(server)
      once(server, 'POST', u.path, () => Promise.reject(new TypeError('offline')))
      show(asNurse)
      await openQuestionnaire('e-1')
      if (server.at['e-1'].questionnaire !== null) await waitFor(() => expect(shownImages()).toEqual(['img-p1']))
      await u.start()
      expect(await screen.findByRole('button', { name: u.check })).toBeTruthy()
      expect(document.body.textContent).toMatch(unknownText)
      if (close) {
        fireEvent.click(run(screen.getByRole('dialog', { name: u.title! }), '閉じる'))
        await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
        expect(main().textContent).toMatch(unknownText)
      }
      expect(posts(server)).toHaveLength(1)
      const [first] = posts(server)
      expect(targetOf(first!).patientId).toBe('p-1')
      if (first!.path.startsWith('/api/encounters/')) expect(first!.path).toContain('/e-1/') // 結び付け直すは、受付をパスで名指しする
      else expect(targetOf(first!).encounterId).toBe('e-1')

      await switchToP2(true)
      expectDiscarded(true)
      expect(posts(server)).toHaveLength(1)
      expect(server.at['e-2'].questionnaire).toEqual(q2())
      await expectP2Writable(server, true)

      const written = posts(server).length
      await openQuestionnaire('e-1')
      await settle()
      expect(checkButtons()).toEqual([])
      expect(posts(server)).toHaveLength(written)
    },
  )
})

describe('HZ-601・HZ-007（3-C・6.2a）：問診のない P1 で、問診を作る要求か続きの要求の結果が分からなくなったとき', () => {
  type Lost = 'answered' | 'unsent' | 'create' | 'next'
  /** 添付は1つの要求で、サーバーで済んで応答だけが失われるか、届かないまま失われる。移すは、作成（済んで応答だけ）か続き（届かないまま）が失われる。どれも1回だけ。 */
  const attaches = [['画像の添付', '1つの要求がサーバーで済んだ後の応答', pickFile, '添付されたか確かめる', 'answered'], ['画像の添付', '1つの要求（サーバーに届いていない）', pickFile, '添付されたか確かめる', 'unsent']] as const
  const moves = [['画像を移す', '問診の作成', transfer, '移されたか確かめる', 'create'], ['画像を移す', '続きの要求', transfer, '移されたか確かめる', 'next']] as const
  const next = /\/image-transfers$/
  const begin = async (start: () => Promise<void> | void, check: string, lost: Lost, has: boolean) => {
    const server = serve({ 'e-2': has ? q2() : null })
    server.misfiled = [waitingImage]
    let dropped = false
    let madeBy: unknown
    server.first = (c) => {
      if (c.method !== 'POST') return undefined
      const drop = !dropped && (lost === 'create' ? create : lost === 'next' ? next : firstImage).test(c.path)
      if (drop) dropped = true
      const offline = () => Promise.reject(new TypeError('offline'))
      if (drop && lost === 'answered') void server.answer(c)
      if (c.path !== '/api/encounters/e-1/questionnaires') return drop ? offline() : undefined
      // 作成の送り直し：同じ requestId なら 200 で同じ問診を返し、違えば 409
      const replay = madeBy !== undefined && c.body.requestId === madeBy
      if (madeBy !== undefined && !replay) return problem(409, 'encounter-has-questionnaire', { questionnaireId: 'q-made' })
      if (!replay) {
        madeBy = c.body.requestId
        server.at['e-1'].questionnaire = questionnaire('q-made', null, { changeNumber: 1, lastChangeKind: 'linked' })
      }
      return drop ? offline() : reply({ questionnaireId: 'q-made', changeNumber: 1 }, replay ? 200 : 201)
    }
    show(asClerk)
    await openQuestionnaire('e-1')
    await screen.findByText('この受付に問診はありません。')
    await start()
    const button = await screen.findByRole('button', { name: check })
    await settle()
    // 自動では送り直さない。ここまでの要求は、どれも P1 のもの
    expect(posts(server)).toHaveLength(lost === 'next' ? 2 : 1)
    expect(document.body.textContent).toMatch(unknownText)
    return { server, button }
  }

  it.each(attaches)('%s（%sが分からない）：切り替えなければ、確かめ直しは最初と同じ1つの要求（requestId・患者・受付・種類・ファイル）で、問診も画像も1つだけになる', async (_, __, start, check, lost) => {
    const { server, button } = await begin(start, check, lost, true)
    expect(screen.queryByText(/画像を添付しました/)).toBeNull()
    fireEvent.click(button)
    await screen.findByText(/画像を添付しました/)
    await waitFor(() => expect(shownImages().join()).toMatch(/^img-new-\d+$/))
    await settle()
    const sent = posts(server)
    expect(sent.map((c) => c.path)).toEqual(Array(2).fill('/api/encounters/e-1/questionnaires/images'))
    expect(Object.fromEntries(sent[0]!.query)).toEqual({ patientId: 'p-1', kind: 'questionnaire', requestId: expect.any(String) })
    expect(String(sent[1]!.query)).toBe(String(sent[0]!.query))
    expect(sent[0]!.raw).toBeInstanceOf(File)
    expect(sent[1]!.raw).toBe(sent[0]!.raw)
    expect((server.at['e-1'].questionnaire!.images as Json[]).map((i) => i.imageId)).toEqual(shownImages())
    // 済んだら、確かめるボタンも文も残らない
    expect(checkButtons()).toEqual([])
    expect(document.body.textContent).not.toMatch(unknownText)
    expect(server.at['e-2'].questionnaire).toEqual(q2())
  })

  it.each(moves)('%s（%sの結果が分からない）：切り替えなければ、確かめ直しは最初と同じ requestId・同じ患者・受付で作成から順に送り、続きは作った問診へ送る', async (_, __, start, check, lost) => {
    const { server, button } = await begin(start, check, lost, true)
    fireEvent.click(button)
    const total = lost === 'create' ? 3 : 4
    await waitFor(() => expect(posts(server)).toHaveLength(total))
    await waitFor(() => expect(shownImages().join()).toMatch(/^img-new-\d+$/))
    await settle()
    const sent = posts(server)
    const made = '/api/encounters/e-1/questionnaires'
    const follow = sent.at(-1)!.path
    expect(follow).toMatch(next)
    expect(follow).toContain('/api/questionnaires/q-made/')
    expect(sent.map((c) => c.path)).toEqual(lost === 'create' ? [made, made, follow] : [made, follow, made, follow])
    const creates = sent.filter((c) => c.path === made)
    expect(creates[0]!.body).toMatchObject({ requestId: expect.any(String), patientId: 'p-1' })
    expect(creates[1]!.body).toEqual(creates[0]!.body)
    const nexts = sent.filter((c) => c.path === follow)
    for (const c of nexts) {
      expect(targetOf(c)).toEqual({ patientId: 'p-1', encounterId: 'e-1' })
      expect([String(c.query), c.body]).toEqual([String(nexts[0]!.query), nexts[0]!.body])
    }
    // 済んだら、確かめるボタンも文も残らない
    await waitFor(() => expect(checkButtons()).toEqual([]))
    expect(document.body.textContent).not.toMatch(unknownText)
    expect(server.at['e-2'].questionnaire).toEqual(q2())
  })

  it.each([...attaches, ...moves].flatMap(([name, stage, ...rest]) => [[name, stage, 'P2 に問診がある', true, ...rest], [name, stage, 'P2 にも問診がない', false, ...rest]] as const))(
    '%s（%sの結果が分からない。%s）：P2 を開いたら何も送らず、P2 の画面に知らせもボタンも残さない。P2 への書き込みは止まらない',
    async (_, __, ___, has, start, check, lost) => {
      const { server } = await begin(start, check, lost, has)
      const count = posts(server).length
      await switchToP2(has)
      expectDiscarded(has)
      expect(posts(server)).toHaveLength(count)
      expect(server.at['e-2'].questionnaire).toEqual(has ? q2() : null)
      await expectP2Writable(server, has)
    },
  )
})

describe('REQ-204 の3・UI-3-8・HZ-006（17.1）：保存していない書き写しがあるまま別の患者を開くと、切り替える前に知らせ、入力を引き継がない', () => {
  const typed = '春子の書きかけの主訴'
  const title = '画面を移る前に確かめてください'
  const start = async () => {
    const server = serve({ 'e-1': questionnaire('q-1', penicillin), 'e-2': questionnaire('q-2', p2Answers) })
    server.suspectedSame = true
    show(asClerk)
    await openQuestionnaire('e-1')
    await waitFor(() => expect(chief().value).toBe('のどが渇く'))
    type(chief(), typed)
    return server
  }
  /** 帯2の「同一人物の疑い」から、画面Q を開いたまま直に P2 を開く。 */
  const openDirectly = () => {
    fireEvent.click(within(screen.getByRole('region', { name: '開いている患者' })).getByRole('button', { name: '患者ID 0000104' }))
    return screen.findByRole('dialog', { name: title })
  }
  /** 受付一覧から P2 の問診を開く。知らせは、一覧へ移るときでも、P2 の行から開くときでもよいが、P2 が開く前に必ず出る。 */
  const openFromList = async () => {
    await act(async () => fireEvent.click(nav().getByRole('button', { name: '受付一覧' })))
    const early = screen.queryByRole('dialog', { name: title })
    if (early !== null) return { dialog: early, atPatient: false }
    fireEvent.click(await screen.findByRole('row', { name: /10:20/ }))
    fireEvent.click(within(screen.getByRole('region', { name: '選んだ行の操作' })).getByRole('button', { name: '問診を開く' }))
    return { dialog: await screen.findByRole('dialog', { name: title }), atPatient: true }
  }
  const banner = () => screen.getByRole('region', { name: '開いている患者' }).textContent
  const expectClean = async (server: Server) => {
    await waitFor(() => expect(allergyDetail()).toBe('架空軟膏Z（かぶれ）'))
    expect(strip().textContent).toContain('0000104')
    expect(chief().value).toBe('')
    expect(inputs()).not.toContain(typed)
    expect(inputs()).not.toContain('ペニシリン')
    expect(main().textContent).not.toContain('保存していない入力があります')
    expect(posts(server)).toEqual([])
  }

  it('知らせに P1 と P2 の両方の氏名を書き、答えるまで P1 のまま。［この画面に残る］なら P1 と入力が残り、その後の保存は P1 に送る', async () => {
    const server = await start()
    const dialog = await openDirectly()
    expect(dialog.textContent).toContain('保存していない入力')
    for (const name of ['春子', '栄子']) expect(dialog.textContent).toContain(name)
    expect(banner()).toContain('春子')
    expect(document.activeElement).toBe(run(dialog, 'この画面に残る'))
    fireEvent.click(run(dialog, 'この画面に残る'))
    await settle()
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(banner()).toContain('春子')
    expect(strip().textContent).toContain('0000101')
    expect(chief().value).toBe(typed)
    expect(posts(server)).toEqual([])
    save()
    await screen.findByText(/書き写しを保存しました/)
    expect(posts(server)).toHaveLength(1)
    expect(posts(server)[0]).toMatchObject({ path: '/api/questionnaires/q-1/entries', body: { patientId: 'p-1', encounterId: 'e-1' } })
  })

  it('［入力を捨てて移る］なら、P2 の問診の欄に P1 の入力がなく、保存の要求も出ていない。P1 に戻っても捨てた入力は出ない', async () => {
    const server = await start()
    const dialog = await openDirectly()
    fireEvent.click(run(dialog, '入力を捨てて移る'))
    await waitFor(() => expect(banner()).toMatch(/氏名架空　栄子/))
    await openQuestionnaire('e-2')
    await expectClean(server)
    await openQuestionnaire('e-1')
    await waitFor(() => expect(chief().value).toBe('のどが渇く'))
    expect(posts(server)).toEqual([])
  })

  it('受付一覧から P2 の問診を開くときも、P2 が開く前に知らせる。残れば P1 の入力が残り、捨てて移れば P2 に引き継がない', async () => {
    const server = await start()
    const asked = await openFromList()
    expect(asked.dialog.textContent).toContain('保存していない入力')
    expect(asked.dialog.textContent).toContain('春子')
    if (asked.atPatient) expect(asked.dialog.textContent).toContain('栄子')
    expect(banner()).toContain('春子')
    fireEvent.click(run(asked.dialog, 'この画面に残る'))
    await settle()
    // 一覧へ移ってから知らせる作りなら、左の列から P1 の問診に戻って見る
    if (screen.queryByRole('region', { name: '見比べる患者' }) === null) fireEvent.click(nav().getByRole('button', { name: /^問診/ }))
    await waitFor(() => expect(chief().value).toBe(typed))
    expect(strip().textContent).toContain('0000101')

    fireEvent.click(run((await openFromList()).dialog, '入力を捨てて移る'))
    await settle()
    await openQuestionnaire('e-2')
    await expectClean(server)
  })
})

describe('9節・17.7・17.11：取り違えを直す操作が失敗したら、完了と読ませず、見ていない変更に自動で当てない', () => {
  const selected = { 結び付け直す: ['img-w1', '架空降圧薬Y'], 画像を移す: ['img-m', null] } as const
  /** 操作と、その失敗が関わる危険事象。 */
  const hazards = [['HZ-606', '画像を取り除く'], ['HZ-605', '結び付けを取り消す'], ['HZ-608', '結び付け直す'], ['HZ-607', '画像を移す']] as const
  const moves = [['HZ-608', '結び付け直す'], ['HZ-607', '画像を移す']] as const
  /** 操作の後に新しく出た知らせ（誤り・注意）の文。「〜しています…」は数えない。 */
  const notices = () => [...document.querySelectorAll('[role="alert"],[role="status"]')].map((n) => n.textContent ?? '').filter((t) => t !== '' && !t.includes('しています'))
  const told = (before: string[]) => notices().filter((t) => !before.includes(t))
  const begin = async (name: FixName, e: EncounterKey) => {
    const f = fixes[name]
    const server = serve()
    f.put(server, e)
    show(asNurse)
    await openQuestionnaire(e)
    return { f, server, dialog: await ready(f) }
  }

  it.each(moves)('%s：「%s」の途中で通信が切れたら、完了と出さず、自動で送り直さない。二度押しでも1回だけ送り、同じ内容の送り直しは同じ requestId', async (_, name) => {
    const { f, server, dialog } = await begin(name, 'e-2')
    const held = holder()
    server.first = (c) => (c.method === 'POST' ? held.hold(c) : undefined)
    const before = notices()
    const button = run(dialog, f.button)
    fireEvent.click(button)
    fireEvent.click(button)
    await waitFor(() => expect(held.pending).toHaveLength(1))
    await settle()
    expect(posts(server)).toHaveLength(1)
    expect(document.body.textContent).not.toMatch(f.finished)
    await held.fail()
    await waitFor(() => expect(told(before)).not.toEqual([]))
    await settle()
    expect(document.body.textContent).not.toMatch(f.finished)
    expect(posts(server)).toHaveLength(1)
    server.first = () => undefined
    fireEvent.click(run(dialog, f.check))
    await waitFor(() => expect(posts(server)).toHaveLength(2))
    const [first, second] = posts(server)
    expect(first!.body.requestId).toEqual(expect.any(String))
    expect([second!.path, second!.body]).toEqual([first!.path, first!.body])
    // 送り直しが通れば、P2 の問診として出て窓は閉じる（通らないまま終わる作りを見逃さない）
    await waitFor(() => expect(screen.queryByRole('dialog', { name: f.title })).toBeNull())
    await waitFor(() => expect(main().textContent).toMatch(name === '結び付け直す' ? f.finished : /2枚目/))
  })

  /** 別の職員が先に済ませたサーバー（問診 q-9・画像 img-m は P1 の再受付 E3 のもの）。 */
  const goneElsewhere = (server: Server) => {
    server.unlinkedList = []
    server.unlinkedDetail = {}
    server.misfiled = []
    server.at['e-3'].questionnaire = questionnaire('q-9', [answer('current_medications', 'yes', '架空降圧薬Y')], { images: [image('img-w1')] })
  }
  const refusals: [...(typeof moves)[number], string, string, (server: Server) => Json][] = [
    ['HZ-608', '結び付け直す', '先に別の受付へ結び付けられた', 'questionnaire-already-linked', (s) => (goneElsewhere(s), {})],
    ['HZ-608', '結び付け直す', 'この受付にもう問診がある', 'encounter-has-questionnaire', (s) => ((s.at['e-2'].questionnaire = q2()), { questionnaireId: 'q-2' })],
    ['HZ-608', '結び付け直す', '患者の食い違い', 'questionnaire-context-mismatch', () => ({})],
    ['HZ-607', '画像を移す', '先に別の問診へ移された', 'questionnaire-image-already-transferred', (s) => (goneElsewhere(s), {})],
    ['HZ-607', '画像を移す', '患者の食い違い', 'questionnaire-context-mismatch', () => ({})],
  ]
  it.each(refusals)('%s：「%s」が断られたら（%s。409 %s）、完了と出さず、選んだ問診・画像の中身を P2 の画面に残さず、自動で送り直さない', async (_, name, __, code, other) => {
    const { f, server, dialog } = await begin(name, 'e-2')
    const [shown, text] = selected[name]
    expect(shownImages()).toContain(shown) // 断られる前は、窓に出ている
    if (text !== null) expect(dialog.textContent).toContain(text)
    const before = notices()
    once(server, 'POST', f.path, () => problem(409, code, other(server)))
    fireEvent.click(run(dialog, f.button))
    await waitFor(() => expect(told(before)).not.toEqual([]))
    await waitFor(() => expect(shownImages()).not.toContain(shown))
    await settle()
    expect(shownImages()).not.toContain(shown)
    expect(document.body.textContent).not.toContain('架空降圧薬Y')
    expect(document.body.textContent).not.toMatch(f.finished)
    expect(posts(server)).toHaveLength(1)
    expect(screen.getByRole('region', { name: '開いている患者' }).textContent).toContain('栄子')
  })

  it('HZ-607：問診のない受付へ画像を移すときに、別の職員が先に問診を作っていたら（409 encounter-has-questionnaire）、見ていないその問診へ自動で移さず、完了と出さない', async () => {
    const server = serve()
    server.misfiled = [waitingImage]
    const f = fixes.画像を移す
    show(asNurse)
    await openQuestionnaire('e-2')
    const dialog = await ready(f)
    server.at['e-2'].questionnaire = q2()
    const before = notices()
    fireEvent.click(run(dialog, f.button)) // 偽のサーバーが 409 を返す
    await waitFor(() => expect(told(before)).not.toEqual([]))
    await waitFor(() => expect(shownImages()).not.toContain('img-m'))
    await settle()
    expect(shownImages()).not.toContain('img-m')
    expect(posts(server).map((c) => c.path)).toEqual(['/api/encounters/e-2/questionnaires'])
    expect(document.body.textContent).not.toMatch(f.finished)
  })

  it.each([['初めの送信', false], ['結果が分からない後の確かめ直し', true]] as const)('HZ-601（6.2a の4）：問診のない受付への最初の添付の間に、別の職員が先に問診を作っていたら（409 encounter-has-questionnaire。%s）、見ていないその問診へ自動で添付せず、完了と出さず、今の問診を出して知らせる', async (_, again) => {
    const server = serve()
    show(asNurse)
    await openQuestionnaire('e-2')
    await screen.findByText('この受付に問診はありません。')
    const before = notices()
    if (again) {
      once(server, 'POST', firstImage, () => Promise.reject(new TypeError('offline')))
      pickFile()
      await screen.findByRole('button', { name: '添付されたか確かめる' })
    }
    server.at['e-2'].questionnaire = q2()
    if (again) fireEvent.click(screen.getByRole('button', { name: '添付されたか確かめる' }))
    else pickFile() // 偽のサーバーが 409 を返す
    await waitFor(() => expect(shownImages()).toEqual(['img-p2']))
    await waitFor(() => expect(told(before).filter((t) => !unknownText.test(t))).not.toEqual([]))
    await settle()
    expect(posts(server).map((c) => c.path)).toEqual(Array(again ? 2 : 1).fill('/api/encounters/e-2/questionnaires/images'))
    expect(server.at['e-2'].questionnaire).toEqual(q2())
    expect(document.body.textContent).not.toMatch(/画像を添付しました/)
    expect(checkButtons()).toEqual([])
    expect(allergyDetail()).toBe('架空軟膏Z（かぶれ）')
  })

  it.each(hazards)('%s：「%s」の間に問診が変わっていたら（409 questionnaire-changed）、変わったことを知らせ、完了と出さず、自動で送り直さない。押し直すと読み直した番号で送る', async (_, name) => {
    const e = name === '画像を取り除く' || name === '結び付けを取り消す' ? 'e-1' : 'e-2'
    const { f, server, dialog } = await begin(name, e)
    const now = server.at[e].questionnaire
    const later = name === '結び付け直す' ? 7 : 4
    if (now === null) putWaiting(server, later)
    else {
      // 別の職員が書き写しを直した。画像の集まりは同じ
      const answers = [answer('chief_complaint', null, '別の職員の主訴')]
      server.at[e].questionnaire = { ...now, changeNumber: later, entry: entry(answers, { versionNumber: 2, enteredBy: clerk }), unansweredStandardKinds: unansweredOf(answers), lastChangedAt: jst('10:06') }
    }
    expect(document.body.textContent).not.toMatch(/変更しました|変わりました/)
    fireEvent.click(run(dialog, f.button))
    await waitFor(() => expect(document.body.textContent).toMatch(/変更しました|変わりました/))
    await settle()
    const sent = () => callsTo(server, 'POST', f.path).map((c: Call) => c.body.expectedChangeNumber)
    expect(sent()).toEqual([later - 1])
    expect(document.body.textContent).not.toMatch(f.finished)
    if (now !== null) expect(server.at[e].questionnaire).toMatchObject({ questionnaireId: now.questionnaireId, changeNumber: later })
    await pressAgain(f)
    await waitFor(() => expect(sent()).toEqual([later - 1, later]))
  })
})
