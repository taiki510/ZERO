// #531（予診の訂正・取消の画面。リスクA）の受入テスト（実装前。テスト担当）：取消の窓、取消した予診の見せ方、操作の順番を入れ替えた確かめ。
// docs/specs/preinterview.md 15.4〜15.7 と、確かめの表の V-PI-6・V-PI-11・V-PI-12・V-PI-14（取消の側）。部品と偽のサーバーは preinterviewEditKit.test.tsx。架空の患者だけを使う。
import { cleanup, fireEvent, render, waitFor, within } from '@testing-library/react'
import { beforeEach, describe, expect, it } from 'vitest'
import { PermissionProvider } from '../auth/Can'
import { parsePatientId } from '../patients/patientId'
import { openFromReception, type Call } from '../questionnaires/testkit.test'
import { PreinterviewPanel } from './PreinterviewPanel'
import {
  button, card, cardShown, clockAt, correctionPath, correctionTitle, dialogClosed, dialogOf, dietitian, dietitianA, expectSays, field, findCard, holder, locked, loseAnswer, nurseA, once, openCorrection, openH, openHistoryOfP1, openP, openVersions, openVoid, physicianA,
  preinterview, press, problem, reasonBox, reply, resendName, says, screenSays, servePreinterviews, settle, show, showVoided, submitName, textOf, type, versionsTitle, voidingBy, voidPath, voids, voidTitle, wholeText, type Kit, type Pi,
} from './preinterviewEditKit.test'

const submit = submitName.void
const nurse = { staffId: 'n-1', displayName: '架空 看子' }
const denies = /していません|できませんでした/
let kit: Kit

function start(extra: Pi[] = []): void {
  clockAt('2026-12-17T10:20:00')
  kit = servePreinterviews([preinterview('pi-a', 'e-1', '2026-12-17T10:03:27', { 'i-pulse': '72', 'i-weight': '584.0' }, { interview: '春子の聞き取り（架空）\n2行目' }), ...extra])
}
async function openNurseP(): Promise<void> {
  show(nurseA)
  await openP('e-1')
}
async function readyToVoid(id = 'pi-a'): Promise<HTMLElement> {
  const dialog = await openVoid(id)
  type(reasonBox(dialog), '別の患者の予診だった')
  return dialog
}
const stays = 'この受付は「予診待ち」に戻りません。'

describe('15.4・15.6：取消の窓と、取消した後（画面P）', () => {
  it('窓に、元に戻せないこと・今の版の全部・相手の患者を書かない注意が出る。理由が空か空白だけなら押せない', async () => {
    start()
    await openNurseP()
    const dialog = await openVoid('pi-a')
    for (const text of ['次の予診を取消にします。元に戻せません。予診は「取消」の印と理由を付けて残ります。受付の状態は変わりません。', '2026/12/17 10:03', '脈拍 72 回/分', '体重 584.0 kg', '春子の聞き取り（架空）', '2行目', '取り違えた相手の患者の氏名・患者IDは書かないでください（この患者の記録に残ります）。', '取消の理由（200文字まで）'])
      expect(says(dialog, text), `窓に「${text}」がない`).toBe(true)
    for (const blank of ['', '　 ']) {
      type(reasonBox(dialog), blank)
      expect(button(dialog, submit).disabled).toBe(true)
      expect(says(dialog, '理由を入れると［取消にする］を押せます。')).toBe(true)
    }
    type(reasonBox(dialog), '別の患者の予診だった')
    expect(button(dialog, submit).disabled).toBe(false)
    press(dialog, 'やめる')
    await dialogClosed(voidTitle)
    expect(voids(kit)).toHaveLength(0)
    expect(document.activeElement).not.toBe(document.body)
  })

  it('PI-H2（HZ-133）：取消すると、値が並びから隠れて「取消」と理由が残り、受付は予診待ちに戻らないと知らせる。フォーカスは知らせへ移る', async () => {
    start()
    kit.server.status = 'pre_examined'
    await openNurseP()
    press(await readyToVoid(), submit)
    await dialogClosed(voidTitle)
    await expectSays('予診を取消しました（10:20）。別の患者の予診だったときは、正しい患者の本日の受付を開いて、新しく記録してください。この受付は「予診待ち」に戻りません。この患者の予診がまだなら、下の欄で記録してください。医師には自動で知らせません。診察が始まっているときは、医師に伝えてください。')
    await waitFor(() => expect(textOf(document.activeElement)).toContain('予診を取消しました'))
    expect(document.activeElement).not.toBe(document.body)
    const now = textOf(card('pi-a'))
    for (const text of ['取消', '架空看子', '別の患者の予診だった', '取消した内容を開く']) expect(now).toContain(text)
    for (const text of ['584.0', '72回/分', '春子の聞き取り']) expect(now).not.toContain(text)
    await expectSays('この受付に、有効な予診はありません（取消 1件）。')
  })

  it('受付がまだ「受付済み」（身長・体重だけの予診）なら、「予診待ちに戻りません」は出さない', async () => {
    start()
    kit.server.status = 'accepted'
    await openNurseP()
    press(await readyToVoid(), submit)
    await dialogClosed(voidTitle)
    await expectSays('予診を取消しました（10:20）。')
    expect(screenSays(stays)).toBe(false)
  })
})

describe('V-PI-6・15.5（HZ-133）：取消した予診の値は、既定でどこにも出ない', () => {
  const secret = ['711.5', '取消した聞き取り（架空）']
  const voided = (by = nurse, profession = 'nurse') =>
    preinterview('pi-v', 'e-1', '2026-12-17T09:58:00', { 'i-weight': '711.5' }, { by, profession, interview: by === nurse ? '取消した聞き取り（架空）' : null, voiding: voidingBy(by, '2026-12-17T10:05:00', '別の患者の予診だった') })
  const live = () => preinterview('pi-live', 'e-1', '2026-12-17T10:08:00', { 'i-pulse': '71' })
  const band = '取消した予診です。有効な予診ではありません。'
  const none = 'この受付に、有効な予診はありません（取消 1件）。'
  /** 既定では値がなく、開くと帯と値が出る。 */
  async function expectFolded(): Promise<void> {
    await cardShown('pi-v')
    for (const s of secret) expect(wholeText()).not.toContain(s)
    expect(screenSays(band)).toBe(false)
    fireEvent.click(within(card('pi-v')).getByRole('button', { name: '取消した内容を開く' }))
    await expectSays(band, card('pi-v'))
    for (const s of secret) expect(textOf(card('pi-v'))).toContain(s)
  }

  it.each([['取消1件だけ', false], ['取消1件と有効1件', true]] as const)('画面P・診察画面（%s）：畳まれ、開くと帯が付く。有効な予診がないときだけ注意が出る。開いた状態は覚えない', async (_, withLive) => {
    clockAt('2026-12-17T10:20:00')
    for (const place of ['P', 'X'] as const) {
      kit = servePreinterviews(withLive ? [voided(), live()] : [voided()], place === 'X' ? { me: { staffId: 'd-1', displayName: '架空 一郎' } } : {})
      show(place === 'P' ? nurseA : physicianA)
      const open = () => (place === 'P' ? openP('e-1') : openFromReception('e-1', '診察画面を開く'))
      await open()
      await expectFolded()
      expect(screenSays(none), `${place}：有効な予診がないという注意`).toBe(!withLive)
      if (place === 'P') {
        await openP('e-1')
        await cardShown('pi-v')
        for (const s of secret) expect(wholeText()).not.toContain(s)
      }
      cleanup()
    }
  })

  it('過去の記録：取消は［取消を表示］を付けたときだけ出て、そのときも畳まれている', async () => {
    clockAt('2026-12-17T10:20:00')
    kit = servePreinterviews([voided(), live()])
    await openHistoryOfP1()
    await cardShown('pi-live')
    expect(findCard('pi-v')).toBeNull()
    await showVoided()
    await expectFolded()
  })

  // 受付一覧の［予診を開く］には preinterview.record が要り、身長・体重だけの職員は（医事職員を兼ねても）画面P に入れない。予診の面だけを、管理栄養士の権限で直に描く
  it('管理栄養士（予診の面だけを直に描く）：血圧だけの有効な予診があるとき「予診はありません」と言い切らず、身長・体重の記録がないとだけ出す', async () => {
    clockAt('2026-12-17T10:20:00')
    kit = servePreinterviews([voided(dietitian, 'dietitian'), preinterview('pi-bp', 'e-1', '2026-12-17T10:08:00', { 'i-sys': '138' })], { me: dietitian, scope: 'height-weight' })
    render(
      <PermissionProvider permissions={dietitianA.permissions}>
        <PreinterviewPanel encounterId="e-1" patientId={parsePatientId('p-1')!} accessReason={null} canRecord />
      </PermissionProvider>,
    )
    await cardShown('pi-v')
    await expectSays('身長・体重の有効な記録はありません（取消 1件）。')
    expect(screenSays('有効な予診はありません')).toBe(false)
  })
})

describe('V-PI-11・V-PI-12・15.6（取消の側。HZ-104、PI-H7）', () => {
  const unknownText = '取消にできたか、確かめられませんでした。'
  const offline = () => Promise.reject(new TypeError('offline'))
  beforeEach(async () => {
    start()
    await openNurseP()
  })
  const sendUnknown = async (): Promise<HTMLElement> => {
    const dialog = await readyToVoid()
    press(dialog, submit)
    await expectSays(unknownText, dialog)
    return dialog
  }

  it.each([['届いていない', false], ['届いていて応答だけがない', true]] as const)('結果が分からない（%s）：理由は読むだけになり、同じ本文・同じ requestId で送り直して、取消は1つだけ残る', async (_, arrived) => {
    if (arrived) loseAnswer(kit, voidPath)
    else once(kit.server, 'POST', voidPath, offline)
    const dialog = await sendUnknown()
    expect(locked(reasonBox(dialog))).toBe(true)
    expect(within(dialog).queryByRole('button', { name: submit })).toBeNull()
    expect(wholeText()).not.toMatch(denies)
    press(dialog, resendName)
    await dialogClosed(voidTitle)
    await expectSays('予診を取消しました（')
    expect(voids(kit)).toHaveLength(2)
    expect(voids(kit)[1]!.body).toEqual(voids(kit)[0]!.body)
    expect(kit.of('pi-a').voiding).toMatchObject({ reason: '別の患者の予診だった' })
  })

  it.each([
    ['403（権限）', () => reply({ title: 'x', status: 403 }, 403)],
    ['409 request-id-reused', () => problem(409, 'request-id-reused')],
    ['5xx', () => reply({ title: 'x', status: 500 }, 500)],
    ['符号のない 400', () => reply({ title: 'x', status: 400 }, 400)],
    ['409 version-not-latest', null],
  ] as const)('送り直しが %s でも、「していません」「できませんでした」と言い切らず、完了とも出さない', async (_, answer) => {
    once(kit.server, 'POST', voidPath, offline)
    const dialog = await sendUnknown()
    expect(wholeText(), 'この試験の前提：送り直す前の画面に、言い切る文がない').not.toMatch(denies)
    if (answer === null) kit.correctedElsewhere('pi-a', { 'i-pulse': '76' })
    else once(kit.server, 'POST', voidPath, answer)
    press(dialog, resendName)
    await waitFor(() => expect(voids(kit)).toHaveLength(2))
    await settle()
    expect(wholeText()).not.toMatch(denies)
    expect(screenSays('予診を取消しました（')).toBe(false)
  })

  it.each([['画面P', false], ['過去の記録', true]] as const)('分からないまま［やめる］（%s）：訂正とは別の文で、「取消」の印で確かめるよう知らせる', async (_, inHistory) => {
    if (inHistory) await openH()
    loseAnswer(kit, voidPath)
    press(await sendUnknown(), 'やめる')
    await dialogClosed(voidTitle)
    await expectSays(`${inHistory ? '［取消を表示］に印を付けて、' : ''}前の取消が記録されたかは、この予診に「取消」の印が付いているかで確かめてください。`)
    if (!inHistory) expect(screenSays('［取消を表示］に印を付けて、')).toBe(false)
    expect(screenSays('予診の版と内容で確かめてください')).toBe(false)
    expect(document.activeElement).not.toBe(document.body)
    expect(voids(kit)).toHaveLength(1)
  })

  it('別の画面で先に訂正されていた：取消さず、中身を今の版に替えて知らせる。もう一度押すと、今の版の番号と新しい requestId で送る', async () => {
    const dialog = await readyToVoid()
    kit.correctedElsewhere('pi-a', { 'i-weight': '58.4' })
    press(dialog, submit)
    await expectSays('この予診は、開いた後に訂正されています（今は第2版）。まだ取消していません。内容を確かめて、もう一度［取消にする］を押してください。', dialog)
    expect(kit.of('pi-a').voiding).toBeNull()
    expect(says(dialog, '体重 58.4 kg')).toBe(true)
    expect(says(dialog, '584.0')).toBe(false)
    press(dialog, submit)
    await dialogClosed(voidTitle)
    expect(voids(kit).map((c) => c.body.expectedVersionNumber)).toEqual([1, 2])
    expect(voids(kit)[1]!.body.requestId).not.toBe(voids(kit)[0]!.body.requestId)
    expect(kit.of('pi-a').voiding).not.toBeNull()
  })

  it('別の画面で先に取消されていた：読むだけにして［閉じる］だけを出し、先の取消の理由を残す', async () => {
    const dialog = await readyToVoid()
    kit.voidedElsewhere('pi-a', '先の理由（架空）')
    press(dialog, submit)
    await expectSays('この予診は、すでに取消されています。', dialog)
    for (const name of [submit, resendName]) expect(within(dialog).queryByRole('button', { name })).toBeNull()
    press(dialog, '閉じる')
    await dialogClosed(voidTitle)
    await expectSays('先の理由（架空）', card('pi-a'))
    expect(screenSays('予診を取消しました（')).toBe(false)
  })

  it('送っている間は、理由と両方のボタンを押せず、Esc でも閉じない。続けて2回押しても1回だけ送る', async () => {
    const dialog = await readyToVoid()
    const held = holder()
    once(kit.server, 'POST', voidPath, (c: Call) => held.hold(c))
    const target = button(dialog, submit)
    fireEvent.click(target)
    fireEvent.click(target)
    await expectSays('取消しています…', dialog)
    expect(button(dialog, 'やめる').disabled).toBe(true)
    expect(locked(reasonBox(dialog))).toBe(true)
    fireEvent.keyDown(dialog, { key: 'Escape' })
    expect(dialogOf(voidTitle)).toBe(dialog)
    await held.deliver(0, (c) => kit.respond(c)!)
    await dialogClosed(voidTitle)
    expect(voids(kit)).toHaveLength(1)
  })

  it('V-PI-14：過去の記録で取消して行が消えても、フォーカスは body に落ちない', async () => {
    await openH()
    press(await readyToVoid(), submit)
    await dialogClosed(voidTitle)
    await waitFor(() => expect(findCard('pi-a')).toBeNull())
    await expectSays('予診を取消しました（')
    await waitFor(() => expect(textOf(document.activeElement)).toContain('予診を取消しました'))
    expect(document.activeElement).not.toBe(document.body)
  })
})

/** 種を固定した乱数（mulberry32）。 */
function random(seed: number): () => number {
  let a = seed
  return () => {
    a = (a + 0x6d2b79f5) | 0
    let t = Math.imul(a ^ (a >>> 15), 1 | a)
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296
  }
}

describe('主な防御（design-and-verification.md 3.5）：訂正・取消・版を開く・やめる・別の画面での訂正・応答なしを、どの順番で並べても、選んだ予診にだけ書き、前の版を変えない', () => {
  const kinds = ['correct', 'conflict', 'lost', 'cancel', 'versions', 'void'] as const
  type Kind = (typeof kinds)[number]

  it.each([531, 1243])('種 %i', async (seed) => {
    clockAt('2026-12-17T14:30:00')
    const places = [['e-1', '2026-12-17T10:0'], ['e-3', '2026-12-17T14:0'], ['e-9', '2026-11-14T09:4']] as const
    kit = servePreinterviews([
      ...places.flatMap(([e, at], p) => [0, 1, 2].map((n) => preinterview(`${e}-${n}`, e, `${at}${n + 1}:2${n}`, { 'i-weight': `${900 + p * 10 + n}.5` }))),
      preinterview('p2', 'e-2', '2026-12-17T10:25:00', { 'i-weight': '61.3' }),
    ])
    /** あるべき姿：予診ごとの、版の順の体重と、取消したか。 */
    const model = new Map(kit.pis.map((p) => [p.id, { weights: [p.versions[0]!.values['i-weight']!], voided: false }]))
    const succeeded = new Map<Kind, number>(kinds.map((k) => [k, 0]))
    const next = random(seed)
    const pick = <T,>(from: readonly T[]): T => from[Math.floor(next() * from.length)]!
    let serial = 400
    const fresh = () => `${(serial++ / 10).toFixed(1)}`
    const log: string[] = []
    /** 守りたい順番（訂正 → 食い違い → 取消）は、乱数に任せず最初に1つ流す。 */
    const plan: Kind[] = ['correct', 'conflict', 'void', 'lost', 'versions', 'cancel']

    await openHistoryOfP1()
    for (let step = 0; step < 26; step++) {
      const alive = [...model].filter(([id, m]) => id !== 'p2' && !m.voided).map(([id]) => id)
      let kind = plan[step] ?? pick(kinds)
      if (kind === 'void' && alive.length <= 4) kind = 'correct'
      const id = pick(alive)
      const mine = model.get(id)!
      const at = `種 ${seed}：${[...log, `${kind}(${id})`].join(' → ')}`
      log.push(`${kind}(${id})`)
      if (kind === 'correct' || kind === 'conflict' || kind === 'lost') {
        const dialog = await openCorrection(id)
        const weight = fresh()
        type(field(dialog, '体重'), weight)
        type(reasonBox(dialog), `架空の理由${step}`)
        if (kind === 'conflict') {
          kit.correctedElsewhere(id, { 'i-pulse': String(60 + step) })
          mine.weights.push(mine.weights[mine.weights.length - 1]!)
        }
        if (kind === 'lost') loseAnswer(kit, correctionPath)
        press(dialog, submitName.correction)
        if (kind === 'conflict') {
          await expectSays(`（今は第${mine.weights.length}版）`, dialog)
          press(dialog, submitName.correction)
        }
        if (kind === 'lost') {
          await expectSays('訂正を記録できたか、確かめられませんでした。', dialog)
          press(dialog, resendName)
        }
        await dialogClosed(correctionTitle)
        mine.weights.push(weight)
      } else if (kind === 'cancel') {
        const dialog = await openCorrection(id)
        type(field(dialog, '体重'), fresh())
        press(dialog, 'やめる')
        press(dialog, '入力を捨てて閉じる')
        await dialogClosed(correctionTitle)
      } else if (kind === 'void') {
        press(await readyToVoid(id), submit)
        await dialogClosed(voidTitle)
        mine.voided = true
      } else {
        // 版の窓は第2版以降にだけある。なければ、先に別の画面での訂正を1つ起こして読み直す
        if (mine.weights.length < 2) {
          kit.correctedElsewhere(id, { 'i-weight': '399.5' })
          mine.weights.push('399.5')
          await openP('e-1')
          await openH()
        }
        const dialog = await openVersions(id)
        await waitFor(() => expect(textOf(dialog), at).toContain(`${mine.weights[0]}kg`))
        const shown = [...textOf(dialog).matchAll(/体重(\d+\.\d)kg/g)].map((m) => m[1])
        expect(shown, at).toEqual([...mine.weights].reverse())
        press(dialog, '閉じる')
        await dialogClosed(versionsTitle)
      }
      succeeded.set(kind, succeeded.get(kind)! + 1)
      // どの順番でも成り立つこと：サーバーの記録があるべき姿と同じ（選んだ予診だけが変わり、前の版は変わらず、P2 には何も書かない）
      expect(Object.fromEntries(kit.pis.map((p) => [p.id, { weights: p.versions.map((v) => v.values['i-weight']), voided: p.voiding !== null }])), at).toEqual(Object.fromEntries(model))
      // 画面の並びも同じ（取消した行は消え、ほかの行は今の値）
      await waitFor(() => {
        for (const [other, m] of model) {
          if (other === 'p2' || m.voided) expect(findCard(other), at).toBeNull()
          else expect(textOf(card(other)), at).toContain(`${m.weights[m.weights.length - 1]!}kg`)
        }
      })
    }
    expect(Math.min(...succeeded.values()), `どの操作も1回以上通した：${log.join(' → ')}`).toBeGreaterThan(0)
    expect(kit.server.calls.filter((c) => c.method === 'POST' && c.path.includes('/preinterviews/')).every((c) => c.body.patientId === 'p-1')).toBe(true)
  }, 120_000)
})
