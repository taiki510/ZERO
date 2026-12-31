// #1521 の実装者の試験：受入テスト（examOutcomeUnknown・examLeaveUnknown）が決めずに置いた所。
// 前の保存が分からないまま次の保存が断られたときの記録の面と帯（画面の設計13節）、確定が分からない間に指示の保存も失敗したときの窓の行（14節）、
// 処方の「作れたか分からない」（#1507）と重なったときの知らせ、済んだ理由が出たままにならないこと。架空の患者・職員・薬だけを使う。
import { configure, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createPost, docPane, examBar, haruko, json, openDocTab, openExam, orderTab, orders, pause, press, pressable, problem, recordFinalize, recordSave, squeeze, start, stop, unmount, writing, type Call, type Desk } from '../documents/documentKit.test'
import { encounterDetail } from '../nextVisit/testkit'
import { draft as rxDraft, line, listJson, p1 as rxPatient, rx, visit, world } from '../prescriptions/correctionKit.test'
import { examLeftHeads, howFinalizeUnknown, notMovedForFinalize, notMovedForRecord, notRevertedForFinalize, notRevertedForRecord, withoutRecordUnknown, type RecordNow } from './leaveExam'

vi.setConfig({ testTimeout: 30000 })
configure({ asyncUtilTimeout: 5000 })
afterEach(stop)

// ---- 偽のサーバー（文書の試験の Desk に、答えだけを足す） ----

const encounterRead = (c: Call) => c.method === 'GET' && c.path === '/api/encounters/e-1'
const diseaseRead = (c: Call) => c.method === 'GET' && c.path === '/api/encounters/e-1/diseases'
const rxCreate = (c: Call) => c.method === 'POST' && c.path === '/api/encounters/e-1/prescriptions'
const rxList = (c: Call) => c.method === 'GET' && c.path === '/api/encounters/e-1/prescriptions'
const rxSave = (c: Call) => c.method === 'PUT' && c.path === '/api/prescriptions/rx-1/draft'
const fail500 = () => problem(500, 'internal-error')
/** 次の保存の応答だけを届かなくする・500 にする。wrote なら、サーバーでは終わっている（revision が進む）。 */
function unknownOnce(desk: Desk, how: '500' | '応答がない', wrote: boolean) {
  if (how === '応答がない') desk.lose(recordSave, wrote)
  else
    desk.answer(recordSave, () => {
      if (wrote) desk.recordRevision++
      return fail500()
    })
}

async function open() {
  const onForbidden = vi.fn()
  const desk = start([], (d) => {
    d.answer(encounterRead, () => json(encounterDetail('e-1', haruko, { status: 'in_examination', statusSequence: 2, everExaminationFinished: false, manualRevertCount: 0, openWork: [], revert: { to: 'accepted', operation: 'appointment.manage', blockedBy: null } })), true)
    d.answer(diseaseRead, () => json({ encounterId: 'e-1', patientId: 'p-1', current: [], cancelled: [] }), true)
  }, undefined, { onForbidden })
  await openExam()
  await waitFor(() => expect(s().readOnly).toBe(false))
  await pause()
  return { desk, onForbidden }
}

// ---- 画面 ----

const s = () => document.getElementById('soap-subjective') as HTMLTextAreaElement
const type = (el: HTMLElement, value: string) => fireEvent.change(el, { target: { value } })
const band = () => document.querySelector('footer .save-state')?.textContent ?? ''
const text = (el: Element = document.body) => squeeze(el.textContent)
const has = (part: string) => text().includes(squeeze(part))
/** 知らせの文（読み上げ用の種類の語を除く）。 */
const said = (n: Element | undefined) => text(n).replace(/^(エラー|注意)：?/, '')
const notices = (part: string) => [...document.querySelectorAll('.notice, [data-kind]')].filter((n) => text(n).includes(squeeze(part)))
const push = async (name: string, scope?: HTMLElement) => {
  press(name, scope)
  await pause()
}
const pressSave = () => push('下書きを保存する')
const pane = () => within(orders()).getByRole('tabpanel')
const openTab = async (name: RegExp) => {
  fireEvent.click(orderTab(name))
  await pause()
}
const makeDocument = async () => {
  await push('療養計画書を作る', docPane())
  await pause()
}

const cannotTell = '保存できたか確かめられませんでした。入力は残っています。'
const unknownBand = '保存できたか不明（上の知らせを見てください）'
const failedBand = '保存できませんでした（上の知らせを見てください）'
const pressAgain = 'もう一度［下書きを保存する］を押してください。'
const invalidDate = '診療の日時が正しくありません。'

const refusals = [
  ['429', () => problem(429, 'too-many-requests'), `${cannotTell}少し待ってから、${pressAgain}`],
  ['400', () => problem(400, 'validation'), `${cannotTell}入力を確かめて、${pressAgain}`],
  ['404', () => problem(404, 'not-found'), `${cannotTell}入力を確かめて、${pressAgain}`],
  ['知らない 409', () => problem(409, 'zz-unknown'), `${cannotTell}入力を確かめて、${pressAgain}`],
  ['403', () => problem(403, 'forbidden'), `${cannotTell}この操作の権限がありません。必要なら管理者に頼んでください。`],
] as const
const firsts = (['500', '応答がない'] as const).flatMap((how) => [true, false].map((wrote) => [how, wrote ? 'サーバーでは終わっていた' : 'サーバーでは終わっていなかった', wrote] as const))

describe('#1521 受入条件2：前の保存が分からないまま、次の保存が断られた（画面の設計13節。「分からない」は、断られただけでは終わらない）', () => {
  it.each(firsts.flatMap(([how, landing, wrote]) => refusals.map(([status, answer, notice]) => [how, landing, status, wrote, answer, notice] as const)))(
    '前が %s（%s）、今度が %s：知らせは1つで、次にすることは今度の答えに合わせ、知らせも帯も「保存できませんでした」に戻らない。入力は残る。保存できたら終わり、その後の 400 は今の文',
    async (how, _, status, wrote, answer, notice) => {
      const { desk, onForbidden } = await open()
      type(s(), '前の保存の訴え')
      unknownOnce(desk, how, wrote)
      await pressSave()
      expect(band()).toBe(unknownBand)

      type(s(), '前の保存の訴えと続き')
      desk.answer(recordSave, answer)
      await pressSave()
      expect(notices(cannotTell)).toHaveLength(1)
      expect(text(notices(cannotTell)[0]!)).toContain(squeeze(notice))
      expect(band()).toBe(unknownBand)
      expect(has('保存できませんでした')).toBe(false)
      expect(has('通信を確かめて')).toBe(false)
      expect(s().value).toBe('前の保存の訴えと続き')
      expect(onForbidden).toHaveBeenCalledTimes(status === '403' ? 1 : 0)

      await pressSave()
      expect(has('保存できたか')).toBe(false)
      expect(band()).toContain('保存しました')
      expect(desk.soap.subjective).toBe('前の保存の訴えと続き')

      type(s(), 'さらに続き')
      desk.answer(recordSave, () => problem(400, 'validation'))
      await pressSave()
      expect(band()).toBe(failedBand)
      expect(notices('保存できませんでした。入力を確かめて、もう一度保存してください。')).toHaveLength(1)
      expect(has('保存できたか')).toBe(false)
    },
  )

  it('500 の後、診療の日時の誤りの 400：日時の欄の文が出て、知らせと帯は「分からない」のまま', async () => {
    const { desk } = await open()
    type(s(), '日時の前の訴え')
    unknownOnce(desk, '500', true)
    await pressSave()
    desk.answer(recordSave, () => problem(400, 'validation', { errors: { clinicalAt: [invalidDate] } }))
    await pressSave()
    expect(has(invalidDate)).toBe(true)
    expect(notices(`${cannotTell}入力を確かめて、${pressAgain}`)).toHaveLength(1)
    expect(band()).toBe(unknownBand)
    expect(has('保存できませんでした')).toBe(false)
  })

  it('前に分からない保存がなければ、診療の日時の誤りの 400 は今の文のまま（帯だけに「保存できませんでした」）', async () => {
    const { desk } = await open()
    type(s(), '日時の前の訴え')
    desk.answer(recordSave, () => problem(400, 'validation', { errors: { clinicalAt: [invalidDate] } }))
    await pressSave()
    expect(has(invalidDate)).toBe(true)
    expect(band()).toBe(failedBand)
    expect(has('保存できたか')).toBe(false)
  })

  it.each(['500', '応答がない'] as const)('%s の後、日時を読めない形にして押した（画面が送らずに止める）：日時の欄の文が出て、知らせと帯は前のまま残る。移るときの窓も「分からない」の文', async (how) => {
    const { desk } = await open()
    type(s(), '日時の前の訴え')
    unknownOnce(desk, how, false)
    await pressSave()
    const notice = `${cannotTell}${how === '応答がない' ? '通信を確かめて、' : ''}${pressAgain}`
    expect(notices(notice)).toHaveLength(1)
    await push('直す')
    type(screen.getByLabelText('時刻'), '99:99')
    const sent = desk.of(recordSave).length
    await pressSave()
    expect(desk.of(recordSave)).toHaveLength(sent)
    expect(has('診療の日時を正しく入れてください')).toBe(true)
    expect(notices(notice)).toHaveLength(1)
    expect(band()).toBe(unknownBand)
    await push('受付一覧', screen.getByRole('navigation', { name: '業務の行き先' }))
    const d = await screen.findByRole('dialog', { name: '画面を移る前に確かめてください' })
    expect(text(d)).toContain(squeeze(examLeftHeads['record-unknown']))
    expect(text(d)).not.toContain('保存できませんでした')
  })
})

describe('#1521・HZ-110：頼んだ操作（破棄・［状態を戻す］）をしていないとき（画面の設計16節）', () => {
  const discard = (c: Call) => c.method === 'POST' && c.path === '/api/records/r-1/discard'
  const recordsRead = (c: Call) => c.method === 'GET' && c.path === '/api/encounters/e-1/records'
  const notDiscarded = '何も破棄していません。下に並べた2つの内容から残すほうを選んでから、もう一度［下書きを破棄する］を押してください。'
  const maybeMine = 'に保存しています（結果を確かめられなかった、この画面の保存かもしれません）。2つを見比べて、残すほうを選んでください。'
  /** 記録の面を送った先（送った順）。jsdom は面を送らないので、最後に送った先が見えている所とみなす。 */
  let shown: Element[] = []
  beforeEach(() => {
    shown = []
    Element.prototype.scrollIntoView = function (this: Element) {
      shown.push(this)
    }
  })
  afterEach(() => {
    delete (Element.prototype as Partial<Element>).scrollIntoView
  })
  const lastShown = () => said(shown.at(-1))
  async function sendDiscard(desk: Desk) {
    desk.answer(discard, () => problem(409, 'draft-revision-conflict', { currentRevision: desk.recordRevision, lastDraftedAt: '2026-12-12T01:20:00Z' }))
    await push('下書きを破棄する')
    const d = screen.getByRole('dialog')
    type(within(d).getByRole('textbox'), '架空の破棄の理由')
    shown = []
    await push('破棄する', d)
    expect(desk.of(discard)).toHaveLength(1)
  }

  it.each([
    ['前の保存が 500（分からない）', true, maybeMine],
    ['前の保存は断られた（400）', false, 'に保存しています。この画面の入力は、まだ保存されていません。'],
  ])('%s後に破棄して衝突した：同じ1つの文で何も破棄していないと書き、誰が保存したかは見比べの知らせだけが書く。衝突の知らせより後に、上の知らせまで面を送る', async (_, unknown, who) => {
    const { desk } = await open()
    type(s(), '破棄の前の訴え')
    if (unknown) unknownOnce(desk, '500', true)
    else desk.answer(recordSave, () => problem(400, 'validation'))
    await pressSave()
    const reread = desk.hold(recordsRead)
    await sendDiscard(desk)
    expect(reread.arrived()).toBe(true)
    expect(has('下に並べた')).toBe(false) // 読み直しを待つ間は、まだ並べていない
    await reread.release()
    await pause()
    expect(notices('破棄していません').map(said)).toEqual([squeeze(notDiscarded)])
    expect(notices('この下書きは')).toHaveLength(1)
    expect(said(notices('この下書きは')[0])).toContain(squeeze(who))
    expect(has('別の画面で')).toBe(!unknown)
    expect(screen.getByRole('heading', { name: '保存されている内容' })).toBeTruthy()
    expect(text()).toContain('破棄の前の訴え')
    expect(shown.map(said).some((t) => t.includes(squeeze(who)))).toBe(true)
    expect(lastShown()).toBe(squeeze(notDiscarded))
    expect(document.activeElement).not.toBe(document.body)

    await push('この画面の入力で保存する')
    expect(has('何も破棄していません')).toBe(false) // 選び終えたら、「下に並べた」は事実でなくなる
  })

  it('破棄の衝突の後、読み直せず並べられなかった：「下に並べた2つの内容から」と書かず、開けなかった画面の知らせだけを出す', async () => {
    const { desk } = await open()
    type(s(), '破棄の前の訴え')
    unknownOnce(desk, '500', true)
    await pressSave()
    desk.answer(recordsRead, fail500, true)
    await sendDiscard(desk)
    expect(has('診察画面を開けませんでした')).toBe(true)
    expect(has('下に並べた')).toBe(false)
  })

  it('分からない保存（届いていた）の後に［状態を戻す］を押して衝突した：衝突の知らせより後に、「状態を戻していません」まで面を送る', async () => {
    const { desk } = await open()
    type(s(), '戻す前の訴え')
    unknownOnce(desk, '500', true)
    await pressSave()
    desk.answer(recordSave, () => problem(409, 'draft-revision-conflict', { currentRevision: desk.recordRevision, lastDraftedAt: '2026-12-12T01:20:00Z' }))
    shown = []
    await push('状態を戻す')
    const notice = notRevertedForRecord({ noResponse: false, now: 'conflict' }, [])
    expect(notices('状態を戻していません').map(said)).toEqual([squeeze(notice)])
    expect(shown.map(said).some((t) => t.includes(squeeze(maybeMine)))).toBe(true)
    expect(lastShown()).toBe(squeeze(notice))
    expect(document.activeElement).not.toBe(document.body)
  })

  it('保存が 500 のまま［状態を戻す］を続けて押した：同じ文がもう出ていても、押すたびにそこまで面を送る（押しても何も起きないように見せない）', async () => {
    const { desk } = await open()
    type(s(), '戻す前の訴え')
    desk.answer(recordSave, fail500, true)
    await pressSave()
    for (const time of [1, 2]) {
      shown = []
      await push('状態を戻す')
      expect(lastShown(), `${time}回目`).toBe(squeeze(notRevertedForRecord({ noResponse: false, now: 'open' }, [])))
    }
  })

  it('保存を断られて（400）［状態を戻す］を押した：もう出ている保存の失敗の知らせまで面を送る', async () => {
    const { desk } = await open()
    type(s(), '断られる訴え')
    desk.answer(recordSave, () => problem(400, 'validation'), true)
    await pressSave()
    shown = []
    await push('状態を戻す')
    expect(lastShown()).toBe(squeeze('保存できませんでした。入力を確かめて、もう一度保存してください。'))
  })

  it('確定できたか分からない間に［状態を戻す］を押した：戻していない知らせまで面を送る（9.4）', async () => {
    const { desk } = await open()
    await unknownFinalize(desk)
    shown = []
    await push('状態を戻す')
    expect(lastShown()).toBe(squeeze(notRevertedForFinalize))
  })
})

describe('#1521 受入条件2：前が応答なしで、今度が断られた（画面の設計14節の問い2。答えは届いているので「通信を確かめて、」を付けない）', () => {
  it.each(refusals.filter(([status]) => status === '400' || status === '429'))('%s：［状態を戻す］・文書へ移る', async (_, answer) => {
    const { desk } = await open()
    type(s(), '離れる前の訴え')
    unknownOnce(desk, '応答がない', true)
    await pressSave()
    desk.answer(recordSave, answer)
    await push('状態を戻す')
    expect(notices(notRevertedForRecord({ noResponse: false, now: 'open' }, []))).toHaveLength(1)
    expect(has('通信を確かめて')).toBe(false)
    expect(screen.queryByRole('dialog')).toBeNull()

    await openDocTab()
    desk.answer(recordSave, answer)
    await makeDocument()
    expect(text(docPane())).toContain(squeeze(notMovedForRecord({ noResponse: false, now: 'open' })))
    expect(has('通信を確かめて')).toBe(false)
    expect(desk.of(createPost)).toEqual([])
  })
})

/** 確定が分からないまま、窓を［やめる］で閉じた。 */
async function unknownFinalize(desk: Desk) {
  await push('内容を確かめて確定する', examBar())
  desk.lose(recordFinalize)
  const d = screen.getByRole('dialog', { name: '記録を確定する' })
  await push('確定する', d)
  await push('やめる', d)
  expect(has('確定できたかどうか分かっていません')).toBe(true)
}
/** 処方を書き始め、その保存を失敗させる（処方の下書きがある間は記録を確定できないので、確定を送った後に始める）。 */
async function failRx(desk: Desk) {
  const w = world({ visits: [visit(rxPatient, { encounterId: 'e-1' })], rxs: [] })
  desk.answer(rxCreate, () => {
    w.rxs = [rx(rxPatient, 'rx-1', { encounterId: 'e-1', versions: [], attempts: 1, draft: rxDraft(1, { revision: 1, lines: [line(1, 'ZX0020', '架空脂質薬Z錠 10')] }) })]
    return json({ prescriptionId: 'rx-1', revision: 1 }, 201)
  })
  desk.answer(rxList, () => json(listJson(w, 'e-1')), true)
  desk.answer(rxSave, fail500, true)
  await openTab(/^処方/)
  await push('新しい処方を書く', pane())
  await waitFor(() => expect(within(pane()).queryByRole('combobox', { name: '院外・院内' })).not.toBeNull())
  type(within(pane()).getByRole('combobox', { name: '院外・院内' }), 'inside')
}
async function writeDisease() {
  await openTab(/^病名/)
  await waitFor(() => expect(pressable(within(pane()).getByRole('button', { name: '病名を付ける' }))).toBe(true))
  await push('病名を付ける', pane())
  type(within(pane()).getByRole('combobox', { name: '病名' }), '打っただけの病名')
  await pause()
}

describe('#1521 受入条件1・2：確定が分からない間に、処方の保存も失敗した（画面の設計14節の問い1。臨床安全の実装前の確かめの推奨）', () => {
  const ways = [
    ['画面を移る', '離れると', '画面を移る前に確かめてください', () => push('受付一覧', screen.getByRole('navigation', { name: '業務の行き先' })), '入力を捨てて移る'],
    ['ログアウト', 'ログアウトすると', 'ログアウトする前に確かめてください', () => push('ログアウト'), '入力を捨ててログアウトする'],
  ] as const
  it.each(ways.flatMap(([name, ...rest]) => [false, true].map((disease) => [name, disease ? 'と、入れかけの病名' : '', disease, ...rest] as const)))(
    '%s（処方の保存の失敗%s）：確定の行を先頭に、指示の行、ほかの入力の行の順に並べ、「診察の記録の入力を…」「保存できませんでした」と書かない',
    async (_, __, disease, leave, title, go, discard) => {
      const { desk } = await open()
      await unknownFinalize(desk)
      if (disease) await writeDisease()
      await failRx(desk)
      await go()
      const d = await screen.findByRole('dialog', { name: title })
      expect([...d.querySelectorAll('p')].map((p) => p.textContent)).toEqual([
        `${examLeftHeads['finalize-unknown']}${leave}、確かめるための［確定されたか確かめる］も消えます。${howFinalizeUnknown}`,
        '今回の指示（処方・検査・依頼）に、保存できたと確かめられていない入力があります。',
        ...(disease ? [examLeftHeads['disease-input']] : []),
        `${leave}、${disease ? '入れた内容' : '保存していない入力'}は失われます。`,
      ])
      expect(within(d).getAllByRole('button').map((b) => b.textContent)).toEqual(['この画面に残る', discard])
    },
  )

  it('［状態を戻す］：ほかに書きかけがなくても、窓を開かずに同じ1文を出す（開き直すと［確定されたか確かめる］が消える）', async () => {
    const { desk } = await open()
    await unknownFinalize(desk)
    await push('状態を戻す')
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(said(notices('状態を戻していません')[0])).toBe(squeeze(notRevertedForFinalize))
    expect(screen.getByRole('button', { name: '確定されたか確かめる' })).toBeTruthy()
  })

  it.each([['最初の確定', false], ['確かめ直し', true]])('%sの答え（200）を待つ間に画面が消えた（ロックなど）：答えが届いても、文書の件数の読み直しを含めて、続きの要求を1つも送らない（次にログインした人の Cookie で送らない）', async (_, again) => {
    const { desk } = await open()
    if (again) await unknownFinalize(desk)
    const held = desk.hold(recordFinalize)
    await push(again ? '確定されたか確かめる' : '内容を確かめて確定する', again ? undefined : examBar())
    await push(again ? '確定されたか確かめる' : '確定する', screen.getByRole('dialog', { name: '記録を確定する' }))
    expect(held.arrived()).toBe(true)
    unmount()
    const sent = desk.calls.length
    await held.release()
    await pause()
    expect(desk.calls.slice(sent)).toEqual([])
  })

  it('［状態を戻す］・文書へ移る：先に確定を確かめるのが順番なので、確定の1文だけを出す。確かめて確定していたと分かったら、どちらの文も消える', async () => {
    const { desk } = await open()
    await unknownFinalize(desk)
    await failRx(desk)
    await push('状態を戻す')
    expect(notices(examLeftHeads['finalize-unknown'])).toHaveLength(1)
    expect(said(notices(examLeftHeads['finalize-unknown'])[0])).toBe(squeeze(notRevertedForFinalize))
    await openDocTab()
    await makeDocument()
    expect(text(docPane())).toContain(squeeze(notMovedForFinalize))
    expect(text(docPane())).not.toContain('今回の指示')
    expect(writing()).toBe(false)

    await push('確定されたか確かめる')
    await push('確定されたか確かめる', screen.getByRole('dialog', { name: '記録を確定する' }))
    await waitFor(() => expect(has('確定しました（')).toBe(true))
    await pause()
    expect(has('分かっていません')).toBe(false)
    expect(has('文書を書く画面へは移っていません')).toBe(false)
    expect(has('状態を戻していません')).toBe(false)
  })
})

describe('#1521・#1507：記録を保存できたかと、処方を作れたかの、両方が分からない', () => {
  const RX = '処方を作れたかどうか分かっていません。'
  const RX_HOW = '処方のタブで、作れたかを確かめてください。'
  let rxAnswer = fail500
  async function bothUnknown() {
    rxAnswer = fail500
    const { desk } = await open()
    desk.answer(rxCreate, () => rxAnswer(), true)
    await openTab(/^処方/)
    await push('新しい処方を書く', pane())
    await waitFor(() => expect(has('処方を作れたか確かめられませんでした。')).toBe(true))
    type(s(), '両方の前の訴え')
    return desk
  }
  /** 作られていないと分かった（サーバーが同じ requestId を探した後の断り）。 */
  async function settleRx() {
    rxAnswer = () => problem(409, 'encounter-examination-finished')
    await openTab(/^処方/)
    await push('作れたか確かめる', pane())
    await waitFor(() => expect(has('処方を作れたか確かめられませんでした。')).toBe(false))
  }

  it.each([
    ['記録が先に保存できた', true],
    ['処方が先に分かった', false],
  ])('［状態を戻す］：1つの知らせに両方を書く。%sら、その分だけを外し、残りが分かったら知らせごと消える', async (_, recordFirst) => {
    const desk = await bothUnknown()
    unknownOnce(desk, '500', false)
    await push('状態を戻す')
    const reason = () => notices('状態を戻していません')
    expect(reason()).toHaveLength(1)
    expect(said(reason()[0])).toBe(squeeze(notRevertedForRecord({ noResponse: false, now: 'open' }, ['prescription-unknown'])))
    if (recordFirst) {
      await pressSave()
      expect(said(reason()[0])).toBe(squeeze(`${RX}状態を戻していません。${RX_HOW}`))
      await settleRx()
    } else {
      await settleRx()
      expect(said(reason()[0])).toBe(squeeze(notRevertedForRecord({ noResponse: false, now: 'open' }, [])))
      await pressSave()
    }
    expect(reason()).toHaveLength(0)
  })

  // #821（PR #1571）は処方のことを保存の失敗の文の後ろに残し、#1521 は保存の結果が分からない間の文を替える。その2つが重なる所
  it.each([
    ['また分からない（500）', fail500, `${cannotTell}${pressAgain}`],
    ['断られた（400）', () => problem(400, 'validation'), `${cannotTell}入力を確かめて、${pressAgain}`],
  ])('［状態を戻す］の後、記録の次の保存が%s：保存の知らせと処方のことを一緒に出す。記録を保存できたら処方のことだけが残り、処方が分かったら消える', async (_, answer, notice) => {
    const desk = await bothUnknown()
    unknownOnce(desk, '500', false)
    await push('状態を戻す')
    desk.answer(recordSave, answer)
    await pressSave()
    expect(notices(RX).map(said)).toEqual([squeeze(`${notice}${RX}${RX_HOW}`)])
    expect(band()).toContain(unknownBand)
    await pressSave()
    expect(notices(RX).map(said)).toEqual([squeeze(`${RX}${RX_HOW}`)])
    expect(has('保存できたか')).toBe(false)
    await settleRx()
    expect(has(RX)).toBe(false)
  })

  it('［状態を戻す］の後、記録の保存がまた分からず、その次が衝突した：押せない［下書きを保存する］を頼む文だけを外し、処方のことは残す', async () => {
    const desk = await bothUnknown()
    unknownOnce(desk, '500', false)
    await push('状態を戻す')
    unknownOnce(desk, '500', true)
    await pressSave()
    desk.answer(recordSave, () => problem(409, 'draft-revision-conflict', { currentRevision: desk.recordRevision, lastDraftedAt: '2026-12-12T01:20:00Z' }))
    await pressSave()
    expect(has('この画面の保存かもしれません')).toBe(true)
    expect(notices(RX).map(said)).toEqual([squeeze(`${RX}${RX_HOW}`)])
    expect(has(pressAgain)).toBe(false)
  })

  it.each([
    ['記録が先に保存できた', true],
    ['処方が先に分かった', false],
  ])('%s：残る理由に文を縮めるだけで、記録の面をその知らせまで送らない（書いている欄を動かさない）', async (_, recordFirst) => {
    const desk = await bothUnknown()
    unknownOnce(desk, '500', false)
    const shown: Element[] = []
    Element.prototype.scrollIntoView = function (this: Element) {
      shown.push(this)
    }
    const sent = () => shown.filter((e) => said(e).startsWith(RX) || said(e).includes('状態を戻していません'))
    try {
      await push('状態を戻す')
      expect(sent()).not.toHaveLength(0)
      shown.length = 0
      await (recordFirst ? pressSave() : settleRx())
      expect(notices('状態を戻していません')).toHaveLength(1)
      expect(sent()).toHaveLength(0)
    } finally {
      delete (Element.prototype as Partial<Element>).scrollIntoView
    }
  })

  it('文書へ移る：1つの知らせに両方を書き、記録を保存できたら、処方の分だけが残る', async () => {
    const desk = await bothUnknown()
    await openDocTab()
    unknownOnce(desk, '500', false)
    await makeDocument()
    expect(text(docPane())).toContain(squeeze(`${RX}${RX_HOW}${notMovedForRecord({ noResponse: false, now: 'open' })}`))
    expect(desk.of(createPost)).toEqual([])
    await pressSave()
    expect(text(docPane())).toContain(squeeze(`${RX}${RX_HOW}文書を書く画面へは移っていません。`))
    expect(text(docPane())).not.toContain('保存できたか')
  })
})

describe('#1521 分かった後に、出したままの理由から済んだことを外す（UI-4-7）', () => {
  const settled: RecordNow = { save: 'settled', finalizeUnknown: false }
  const open_: RecordNow = { save: 'open', finalizeUnknown: false }
  const conflict: RecordNow = { save: 'conflict', finalizeUnknown: false }
  const disease = '入れかけの病名があります（病名は確定するまで保存されません）。'
  const rest = '残っている入力を保存・確定するか消してから、もう一度［状態を戻す］を押してください。'
  const unknown = { noResponse: false, now: 'open' } as const
  const lost = { noResponse: true, now: 'open' } as const
  const collided = { noResponse: false, now: 'conflict' } as const
  it.each<[string, string, RecordNow, string | null]>([
    ['保存できた（［状態を戻す］）', notRevertedForRecord(unknown, []), settled, null],
    ['保存できた（応答がなかった）', notRevertedForRecord(lost, []), settled, null],
    ['保存できた（文書）', notMovedForRecord(unknown), settled, null],
    ['選び終えて保存できた', notRevertedForRecord(collided, []), settled, null],
    ['選び終えて保存できた（文書）', notMovedForRecord(collided), settled, null],
    ['まだ分からない', notRevertedForRecord(lost, []), open_, notRevertedForRecord(lost, [])],
    ['まだ選んでいない', notMovedForRecord(collided), conflict, notMovedForRecord(collided)],
    ['保存できたが、入れかけの病名が残っている', notRevertedForRecord(unknown, ['disease-input']), settled, `${disease}状態を戻していません。${rest}`],
    ['確定が分かった', notRevertedForFinalize, settled, null],
    ['確定が分かった（文書）', notMovedForFinalize, settled, null],
    ['確定がまだ分からない', notRevertedForFinalize, { save: 'settled', finalizeUnknown: true }, notRevertedForFinalize],
    ['関係のない知らせ', '受付の状態を戻しました。', settled, '受付の状態を戻しました。'],
    ['断られただけの理由', '診察の下書きを保存できませんでした。入力は残っています。', settled, '診察の下書きを保存できませんでした。入力は残っています。'],
  ])('%s', (_, before, now, after) => {
    expect(withoutRecordUnknown(before, now)).toBe(after)
  })
})
